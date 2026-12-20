using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avatcado;
using Avatcado.AspNetCore;
using Avatcado.Testing;
using Microsoft.AspNetCore.TestHost;

// Run the entire ASP.NET Core pipeline in memory with synthetic responses.
const string signingSecret = "whsec_synthetic_demo";
const string number = "DE111111111";
using var fake = new FakeHandler().Vat(number).Vat(number, valid: false)
    .Error(503, "upstream_unavailable").Vat(number, stale: true);
var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
builder.Services.AddRouting();
builder.WebHost.UseTestServer();
builder.Services.AddAvatcadoForTesting(fake);
builder.Services.Configure<AvatcadoAspNetOptions>(o => o.WebhookSigningSecret = signingSecret);
builder.Services.AddSingleton<DemoInbox>();
await using var app = builder.Build();

app.MapPost("/checkout", async Task<IResult> (CheckoutInput input, IRegistrationValidator registration, CancellationToken token) =>
{
    var check = await registration.CheckVatAsync(input.Number, cancellationToken: token);
    return check.Status switch
    {
        RegistrationStatus.Malformed => Results.BadRequest("Check the number and country prefix."),
        RegistrationStatus.Registered => Results.Ok("Registration confirmed in the simulation."),
        RegistrationStatus.Unregistered => Results.UnprocessableEntity("Registration was not confirmed."),
        _ => Results.Accepted(value: "Check pending. Keep the order for review.")
    };
});

app.MapPost("/callbacks", async Task<IResult> (HttpRequest request, AvatcadoWebhookReader reader,
    DemoInbox inbox, CancellationToken token) =>
{
    try
    {
        var message = await reader.ReadAsync(request, token);
        inbox.Accept(message);
        return Results.NoContent();
    }
    catch (WebhookVerificationException) { return Results.BadRequest(); }
    catch (BadHttpRequestException error) { return Results.StatusCode(error.StatusCode); }
});

using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
await app.StartAsync(stop.Token);
using var http = app.GetTestClient();
await Submit("DE123", 400);
await Submit(number, 200);
await Submit(number, 422);
await Submit(number, 202);
await Submit(number, 202);
fake.AssertDone();

const string payload = """
    {"event":"validation.completed","created_at":"2026-03-04T00:00:00Z",
    "data":{"valid":true,"vat_number":"DE111111111","country_code":"DE",
    "requested_at":"2026-03-04T00:00:00Z","company":null},
    "meta":{"request_id":"offline-job-1","source":"test","stale":false,"source_status":"live"}}
    """;
await Deliver("attempt-1", payload, 204);
await Deliver("attempt-2", payload, 204);
await Deliver("attempt-3", payload + " ", 400);
if (app.Services.GetRequiredService<DemoInbox>().Count != 1)
    throw new InvalidOperationException("The inbox missed a job or accepted a duplicate.");
Console.WriteLine("One unique job accepted.");

async Task Submit(string value, int expected)
{
    using var response = await http.PostAsJsonAsync("/checkout", new CheckoutInput(value), stop.Token);
    Expect(response, expected);
}

async Task Deliver(string deliveryId, string body, int expected)
{
    var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
    var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingSecret),
        Encoding.UTF8.GetBytes(timestamp + "." + payload));
    using var request = new HttpRequestMessage(HttpMethod.Post, "/callbacks")
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
    request.Headers.Add("X-Avatcado-Delivery-Id", deliveryId);
    request.Headers.Add("X-Avatcado-Timestamp", timestamp);
    request.Headers.Add("X-Avatcado-Signature", "sha256=" + Convert.ToHexStringLower(digest));
    using var response = await http.SendAsync(request, stop.Token);
    Expect(response, expected);
}

static void Expect(HttpResponseMessage response, int expected)
{
    if ((int)response.StatusCode != expected) throw new InvalidOperationException("Unexpected HTTP outcome.");
    Console.WriteLine(expected);
}

internal sealed class CheckoutInput(string number)
{
    public string Number { get; } = number;
}

// In production, persist the signed identity and pending work atomically for the receiving account.
internal sealed class DemoInbox
{
    private readonly ConcurrentDictionary<string, WebhookEvent> _received = new();
    public int Count => _received.Count;

    public void Accept(WebhookEvent message)
    {
        var key = message switch
        {
            ValidationCompletedEvent completed => "job/" + completed.Meta.RequestId,
            ValidationFailedEvent failed => "job/" + failed.Meta.RequestId,
            BatchCompletedEvent batch => "batch/" + batch.Data.BatchId,
            _ => null
        };
        if (key is not null) _received.TryAdd(key, message);
    }
}
