using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using Avatcado.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Avatcado.Contract;

// This consumer depends only on the installed integration and ASP.NET Core.
internal static class ContractSuite
{
    internal const string Key = "avat_test_sdk_fixture";
    private static void Check(bool success)
    {
        if (!success) throw new InvalidOperationException("The installed client failed a required contract check.");
    }

    internal static JsonElement Read(string path)
    {
        var root = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path));
        var entries = root.GetProperty("cases");
        Check(root.GetProperty("version").GetInt32() == 1 && entries.GetArrayLength() == 53);
        Check(entries.EnumerateArray().Select(c => c.GetProperty("id").GetString()).Distinct().Count() == 53);
        Check(entries.EnumerateArray().Select(c => c.GetProperty("operation").GetString()).Distinct().Count() == 14);
        return root;
    }

    internal static Uri Loopback(string? origin)
    {
        if (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Port > 0 &&
            origin == $"http://127.0.0.1:{uri.Port.ToString(CultureInfo.InvariantCulture)}")
            return uri;
        throw new InvalidOperationException("An explicit numeric loopback URL and port are required.");
    }

    internal static async Task OfflineAsync(JsonElement sample, CancellationToken token)
    {
        using var handler = new ContractHandler(sample);
        var services = new ServiceCollection();
        services.AddAvatcado(o => o.ApiKey = Key).ConfigurePrimaryHttpMessageHandler(() => handler);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<AvatcadoClient>();
        await VerifyAsync(client, sample, token);
        Check(handler.Calls == 1);
    }

    internal static async Task GatewayAsync(JsonElement root, AvatcadoClient client, Uri origin, CancellationToken token)
    {
        await Task.WhenAll(root.GetProperty("cases").EnumerateArray().Select(c => VerifyAsync(client, c, token)));
        using var http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, "/__sdk/callbacks"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        using var response = await http.SendAsync(request, token);
        Check(response.StatusCode == HttpStatusCode.OK);
        var actual = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsByteArrayAsync(token));
        var expected = JsonSerializer.SerializeToElement(Callbacks(root));
        Check(JsonElement.DeepEquals(actual, expected));
        await CheckCallbacksAsync(actual.EnumerateArray().ToArray(), root, token);
    }

    private static JsonElement[] Callbacks(JsonElement root) =>
        root.GetProperty("cases").EnumerateArray()
            .Where(item => item.TryGetProperty("callbacks", out _))
            .SelectMany(item => item.GetProperty("callbacks").EnumerateArray()).ToArray();

    internal static Task CheckCallbacksAsync(JsonElement root, CancellationToken token) =>
        CheckCallbacksAsync(Callbacks(root), root, token);

    private sealed class Clock(DateTimeOffset instant) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => instant;
    }

    private static async Task CheckCallbacksAsync(JsonElement[] callbacks, JsonElement root, CancellationToken token)
    {
        Check(callbacks.Length == 5);
        var secret = root.GetProperty("webhook_secret").GetString()!;
        foreach (var callback in callbacks)
        {
            var bytes = Encoding.UTF8.GetBytes(callback.GetProperty("body").GetString()!);
            var headers = callback.GetProperty("headers").Deserialize<Dictionary<string, string>>()!;
            var now = DateTimeOffset.FromUnixTimeSeconds(
                long.Parse(headers["x-avatcado-timestamp"], CultureInfo.InvariantCulture));
            var parsed = await ReadAsync(bytes, now);
            Check(JsonElement.DeepEquals(parsed.Raw, JsonSerializer.Deserialize<JsonElement>(bytes)));
            Check(parsed.DeliveryId == headers["x-avatcado-delivery-id"]);
            Inspect(parsed, parsed.Raw);
            await MustRejectAsync([.. bytes, 32], now);
            await MustRejectAsync(bytes, now.AddSeconds(301));

            async Task<WebhookEvent> ReadAsync(byte[] value, DateTimeOffset instant)
            {
                var services = new ServiceCollection();
                services.AddSingleton<TimeProvider>(new Clock(instant));
                services.AddAvatcado(o => { o.Enabled = false; o.WebhookSigningSecret = secret; });
                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                var request = new DefaultHttpContext().Request;
                request.Body = new MemoryStream(value, writable: false);
                foreach (var header in headers) request.Headers[header.Key] = header.Value;
                return await scope.ServiceProvider.GetRequiredService<AvatcadoWebhookReader>().ReadAsync(request, token);
            }

            async Task MustRejectAsync(byte[] value, DateTimeOffset instant)
            {
                try
                {
                    await ReadAsync(value, instant);
                }
                catch (WebhookVerificationException)
                {
                    return;
                }
                throw new InvalidOperationException("The verifier accepted an invalid callback.");
            }
        }
    }

    private static void Inspect(object? actual, JsonElement wire)
    {
        if (actual is JsonElement raw)
        {
            Check(JsonElement.DeepEquals(raw, wire));
            return;
        }
        if (wire.ValueKind == JsonValueKind.Null)
        {
            Check(actual is null);
            return;
        }
        Check(actual is not null);
        switch (wire.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var member in wire.EnumerateObject())
                {
                    if (actual is IReadOnlyDictionary<string, string> headers)
                        Inspect(headers[member.Name], member.Value);
                    else
                    {
                        if (actual is AvatcadoException && member.Name == "message") continue;
                        var property = actual!.GetType().GetProperties()
                            .Single(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name) == member.Name);
                        Inspect(property.GetValue(actual), member.Value);
                    }
                }
                if (actual is VatValidation vat && !wire.TryGetProperty("consultation_number", out _))
                    Check(vat.ConsultationNumber is null);
                break;
            case JsonValueKind.Array:
                var items = ((IEnumerable)actual!).Cast<object>().ToArray();
                Check(items.Length == wire.GetArrayLength());
                for (int i = 0; i < items.Length; i++) Inspect(items[i], wire[i]);
                break;
            case JsonValueKind.String:
                if (actual is DateTimeOffset date) Check(date == wire.GetDateTimeOffset());
                else Check(actual!.ToString() == wire.GetString());
                break;
            case JsonValueKind.Number:
                Check(Convert.ToDecimal(actual, CultureInfo.InvariantCulture) == wire.GetDecimal());
                break;
            default:
                Check(actual is bool flag && flag == wire.GetBoolean());
                break;
        }
    }

    private static async Task VerifyAsync(AvatcadoClient client, JsonElement entry, CancellationToken token)
    {
        var expected = entry.GetProperty("response");
        var status = expected.GetProperty("status").GetInt32();
        var body = expected.GetProperty("body");
        var headers = expected.GetProperty("headers").Deserialize<Dictionary<string, string>>()!;
        RateLimitInfo limits;
        try
        {
            var result = await InvokeAsync(client, entry, token);
            Check((int)result.StatusCode == status && JsonElement.DeepEquals(result.Raw, body));
            Inspect(result, body);
            limits = result.RateLimit;
        }
        catch (AvatcadoException error)
        {
            Check((int?)error.StatusCode == status && status >= 400);
            Check(error.RequestId == body.GetProperty("meta").GetProperty("request_id").GetString());
            Inspect(error, body.GetProperty("error"));
            limits = error.RateLimit;
        }

        int? Count(string key) => headers.TryGetValue(key, out var text) ? int.Parse(text, CultureInfo.InvariantCulture) : null;
        Check(limits.Limit == Count("x-ratelimit-limit"));
        Check(limits.Remaining == Count("x-ratelimit-remaining"));
        Check(limits.BurstLimit == Count("x-burst-limit"));
        Check(limits.BurstRemaining == Count("x-burst-remaining"));
        Check(limits.RetryAfter?.TotalSeconds == Count("retry-after"));
        Check(limits.Reset == (headers.TryGetValue("x-ratelimit-reset", out var reset)
            ? DateTimeOffset.Parse(reset, CultureInfo.InvariantCulture) : null));
    }

    private static async Task<ApiResponse> InvokeAsync(AvatcadoClient client, JsonElement entry, CancellationToken token)
    {
        var request = entry.GetProperty("request");
        var id = request.GetProperty("headers").GetProperty("x-request-id").GetString();
        var path = request.GetProperty("path").GetString()!.Split('?', 2);
        var parts = path[0].Split('/');
        var query = path.Length == 2 ? path[1].Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1])) : new Dictionary<string, string>();
        request.TryGetProperty("body", out var body);
        string? Value(string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value)
            ? value.ToString() : query.GetValueOrDefault(name);
        bool? Flag(string name) => Value(name) is { } flag ? bool.Parse(flag) : null;
        string[] Numbers() => body.GetProperty("vat_numbers").Deserialize<string[]>()!;
        var options = new VatValidationOptions
        {
            RequesterVatNumber = Value("requester_vat_number"),
            Cache = Flag("cache"),
            Fallback = Flag("fallback")
        };
        return entry.GetProperty("operation").GetString() switch
        {
            "validateVatNumber" => await client.Vat.ValidateAsync(Value("vat_number")!, options, id, token),
            "validateEoriNumber" => await client.Eori.ValidateAsync(Value("eori_number")!, Flag("cache"), id, token),
            "listVatRates" => await client.Rates.ListAsync(id, token),
            "getVatRateByCountry" => await client.Rates.GetAsync(parts[3], id, token),
            "batchValidateVatNumbers" => await client.Vat.ValidateBatchAsync(Numbers(), options, id, token),
            "asyncValidateVatNumber" => await client.AsyncVat.SubmitAsync(Value("vat_number")!, options, id, token),
            "asyncBatchValidateVatNumbers" => await client.AsyncVat.SubmitBatchAsync(Numbers(), options, id, token),
            "getWebhookConfig" => await client.Webhooks.GetConfigAsync(id, token),
            "putWebhookConfig" => await client.Webhooks.SetConfigAsync(Value("url")!, Flag("enabled"), id, token),
            "deleteWebhookConfig" => await client.Webhooks.DeleteConfigAsync(id, token),
            "testWebhook" => await client.Webhooks.TestAsync(id, token),
            "listWebhookDeliveries" => await client.Webhooks.ListDeliveriesAsync(
                Value("limit") is { } number ? int.Parse(number, CultureInfo.InvariantCulture) : null,
                Value("cursor"), Value("status"), id, token),
            "getWebhookDelivery" => await client.Webhooks.GetDeliveryAsync(parts[4], id, token),
            "replayWebhookDelivery" => await client.Webhooks.ReplayDeliveryAsync(parts[4], id, token),
            _ => throw new InvalidOperationException("Unsupported operation.")
        };
    }

    private sealed class ContractHandler(JsonElement sample) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            var expected = sample.GetProperty("request");
            Check(request.Method.Method == expected.GetProperty("method").GetString());
            Check(request.RequestUri!.PathAndQuery == expected.GetProperty("path").GetString());
            Check(request.Headers.Authorization?.ToString() == "Bearer " + Key);
            foreach (var header in expected.GetProperty("headers").EnumerateObject())
            {
                if (header.Name == "content-type")
                    Check(request.Content?.Headers.ContentType?.ToString() == header.Value.GetString());
                else
                    Check(request.Headers.GetValues(header.Name).Single() == header.Value.GetString());
            }
            if (expected.TryGetProperty("body", out var body))
                Check(JsonElement.DeepEquals(body,
                    JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsByteArrayAsync(token))));
            else
                Check(request.Content is null);
            var response = sample.GetProperty("response");
            var result = new HttpResponseMessage((HttpStatusCode)response.GetProperty("status").GetInt32())
            {
                Content = new StringContent(response.GetProperty("body").GetRawText(), Encoding.UTF8, "application/json")
            };
            foreach (var header in response.GetProperty("headers").EnumerateObject())
                if (header.Name != "content-type")
                    result.Headers.TryAddWithoutValidation(header.Name, header.Value.GetString());
            return result;
        }
    }
}
