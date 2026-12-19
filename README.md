# Avatcado for ASP.NET Core

Check VAT, GST and EORI registrations in a checkout, validate local form input and authenticate incoming callbacks. Use ASP.NET Core options and request scopes with the [Avatcado .NET SDK](https://github.com/avatcado/avatcado-dotnet).

## Install

This repository contains the `0.1.0` release candidate. Until both packages are published, use the [local package verification instructions](CONTRIBUTING.md). Once available on NuGet, add the integration to an ASP.NET Core 10 or 11 project.

```sh
dotnet add package Avatcado.AspNetCore --version 0.1.0
```

The package targets `net10.0`, uses the `Microsoft.AspNetCore.App` shared framework and depends on `Avatcado` from `0.1.0` inclusive to `0.2.0` exclusive. Both supported runtimes run the full suite, application and installed consumer.

## See the three main outcomes offline

Run this as `Program.cs` in an ASP.NET Core project. It needs no API key or internet connection. Every queued reply must be used.

```csharp
using Avatcado.AspNetCore;
using Avatcado.Testing;
using Microsoft.Extensions.DependencyInjection;

const string number = "DE111111111";
using var replies = new FakeHandler()
    .Vat(number)
    .Vat(number, valid: false)
    .Error(503, "upstream_unavailable");

var services = new ServiceCollection().AddAvatcadoForTesting(replies);
using var provider = services.BuildServiceProvider(validateScopes: true);
using var scope = provider.CreateScope();
var validator = scope.ServiceProvider.GetRequiredService<IRegistrationValidator>();
for (var index = 0; index < 3; index++)
{
    var result = await validator.CheckVatAsync(number);
    Console.WriteLine(result.Status);
}
replies.AssertDone();
```

Expect `Registered`, `Unregistered` and `Unavailable` in that order. The [checkout application](examples/Checkout/Program.cs) also runs a complete HTTP pipeline with in-memory requests, a signed webhook and a repeated delivery.

## Connect an ASP.NET Core application

Put a test credential in your server's secret provider using the key `Avatcado:ApiKey`. The default ASP.NET Core environment provider maps `Avatcado__ApiKey` to this key. Keep secrets out of source, client-side forms, URLs and logs.

Add the following to a web application's `Program.cs`. Protect the validation endpoint with your application's authentication and rate limits before exposing it. This minimal route has no authentication of its own. Queue any required follow-up work before acknowledging a pending order.

```cs
using Avatcado.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAvatcado(builder.Configuration.GetSection("Avatcado"));
var app = builder.Build();

app.MapPost("/registration", async Task<IResult> (
    RegistrationInput input, IRegistrationValidator validator, CancellationToken token) =>
{
    var check = await validator.CheckVatAsync(input.Number, cancellationToken: token);
    return check.Status switch
    {
        RegistrationStatus.Malformed => Results.BadRequest("Check the number and country prefix."),
        RegistrationStatus.Registered => Results.Ok(new { registered = true, check.Mode }),
        RegistrationStatus.Unregistered => Results.Ok(new { registered = false, check.Mode }),
        _ => Results.Accepted(value: "Verification is pending.")
    };
});

app.Run();

internal sealed class RegistrationInput
{
    public required string Number { get; set; }
}
```

With a test credential on the server, send `{"number":"DE111111111"}` to this local route. Expect `registered` to be `true` and `mode` to be `"test"`. Try `DE000000000` for a completed negative answer and `DE999999999` for an outage. These requests contact Avatcado. Test results are simulations. Use a separate production credential for real decisions. Regular responses can omit `mode`.

Use `CheckEoriAsync(number, cache: false, cancellationToken: token)` for an EORI check. Supply `new VatValidationOptions { RequesterVatNumber = requester }` as the second VAT argument when you need a requester. The SDK preserves omitted cache and fallback settings. A requester normally disables both. Pass a non-sensitive `requestId` to correlate a call.

## Keep form validation local

Import `Avatcado.AspNetCore` and `System.ComponentModel.DataAnnotations`. Add `[Required, VatNumber]` to a VAT or GST string property and `[EoriNumber]` to an optional EORI property. Set `ErrorMessage` or configure localized resources on either attribute. Empty and null values pass the format attributes, so add `[Required]` when appropriate.

These attributes need no API key or service registration. They check supported prefixes, syntax and applicable checksums. They never perform an HTTP lookup. Use `NumberFormats.CheckVat(value)` or `NumberFormats.CheckEori(value)` from `Avatcado` to distinguish `Recognized`, `Malformed` and `Unsupported`. A recognized format alone provides no proof of registration.

MVC's `[ApiController]` handles invalid models before the action runs. In Minimal APIs, invoke the explicit validator as above, or enable the framework's validation feature for your models. See the [MVC integration tests](tests/Avatcado.AspNetCore.Tests/ApplicationTests.cs).

## Handle every result

| `RegistrationStatus` | Meaning | Application response |
| --- | --- | --- |
| `Registered` | Fresh positive, possibly simulated | Check the mode and apply your policy |
| `Unregistered` | Fresh negative, possibly simulated | Explain the result and allow correction |
| `Malformed` | The number failed local syntax or its precise API format check | Ask for a corrected value |
| `Unsupported` | Unknown jurisdiction | Offer an alternate verification path |
| `Disabled` | The application disabled outbound checks | Keep the local result separate |
| `Review` | Cached, fallback, incomplete or mismatched evidence | Hold the decision for review |
| `Unavailable` | Timeout, transport failure, bad response, quota or provider outage | Keep the order pending and schedule a safe recheck |

A positive or negative decision requires the submitted identifier after normalization, its country code and the expected source. The response must have `source_status: live`, `cached: false`, `stale: false` and no cache timestamp. A stored result remains in `Review` even within the usual cache lifetime. To request a fresh check explicitly, pass `new VatValidationOptions { Cache = false, Fallback = false }` for VAT or `cache: false` for EORI. Missing public company details alone never change the decision.

Test keys require a simulated response from the test source. Live keys require a regular response from the primary register for that number. The validator recognizes current and legacy credential prefixes. Unexpected credentials, a different identifier, an unknown register or a test response on a live key produce `Review`. The underlying SDK still exposes the full API response for custom workflows.

Inspect `RequestId`, `Code`, `Source`, `SourceStatus`, `Cached`, `CachedAt`, `Stale`, `Mode` and `RateLimit` on the returned `RegistrationCheck`. An allowance error may include `RateLimit.RetryAfter`. Authentication, permissions and unrelated parameter errors still raise typed `AvatcadoException` subclasses. Treat these as server configuration issues. Caller cancellation propagates as `OperationCanceledException`.

## Configure the integration

Use the section overload above or `services.AddAvatcado(options => { ... })`. The package validates settings on startup. Each request gets a scoped SDK client and an options snapshot. Reloaded configuration applies to subsequent scopes. In a background service, create a scope per operation.

| Option | Default | Details |
| --- | --- | --- |
| `Enabled` | `true` | Set to `false` for local checks or a receiver without outbound access |
| `ApiKey` | unset | Required when enabled |
| `BaseUrl` | `https://api.avatcado.com` | Trusted HTTPS origin without `/v1`. Numeric loopback HTTP is allowed for tests |
| `Timeout` | `00:00:10` | Per attempt, including the response body |
| `TotalTimeout` | unset | Optional cap on all attempts and waits |
| `MaxRetries` | `0` | Up to five additional attempts |
| `MaxRetryDelay` | `00:01:00` | Refuse a longer delay |
| `WebhookSigningSecret` | unset | Separate credential required by the reader |
| `WebhookTolerance` | `00:05:00` | Maximum clock difference, capped at 15 minutes |
| `MaxWebhookBodyBytes` | `1048576` | Raw bytes, from 1 to 8388608 |

Use `Avatcado__TotalTimeout=00:00:03` to cap a checkout lookup at three seconds. Set `Avatcado__Enabled=false` to disable outbound calls. Resolving `AvatcadoClient` directly while disabled throws. Local annotations and the webhook reader remain available.

The registration returns an `IHttpClientBuilder`. Chain `ConfigurePrimaryHttpMessageHandler` to install an application-owned transport policy. Defaults disable redirects, cookies, proxies and factory request logging. Keep the same protections with custom handlers. Request URLs can contain identifiers. Avoid logging raw requests, credentials or customer data in tracing, middleware, exceptions and infrastructure logs.

Leave automatic retries in one layer. The SDK retries only when configured. Eligible reads can retry transient network failures, timeouts and HTTP 502, 503 or 504. A pre-dispatch 429 `burst_limit_exceeded` can also be retried, including on writes. Ambiguous writes require reconciliation. Pass the ASP.NET request cancellation token to every call.

Register a custom `IRegistrationValidator` before `AddAvatcado` to supply a business-specific decision policy. Inject `AvatcadoClient` to access company details, rates, batches, asynchronous jobs, webhook administration and delivery controls. See the [SDK guide](https://github.com/avatcado/avatcado-dotnet#operations) for all 14 operations. Register this integration once per service collection. The standalone SDK's string overload registers a separate singleton and should be used by itself.

## Receive a signed webhook

Configure `Avatcado__WebhookSigningSecret` independently of the API key. In an endpoint accepting `HttpRequest request`, `AvatcadoWebhookReader reader` and `CancellationToken token`, call `await reader.ReadAsync(request, token)` before binding JSON. The reader verifies the timestamp, exact bytes and signature, preserving duplicate header values for rejection. It rewinds seekable streams. Non-seekable streams are consumed.

Reject `WebhookVerificationException` with HTTP 400. Honor `BadHttpRequestException.StatusCode` for an inconsistent content length or a body over the configured limit. Respond with success only after durable acceptance. Deduplicate within the receiving account using the signed `Meta.RequestId` on `ValidationCompletedEvent` and `ValidationFailedEvent`, or `Data.BatchId` on `BatchCompletedEvent`. The delivery header is unsigned. Connectivity tests and authenticated unknown events can be acknowledged without updating registrations.

The [checkout example](examples/Checkout/Program.cs) exercises tampering and repeated delivery using an in-memory inbox. Use a unique database constraint and save pending processing work in the same transaction in production.

## Test your application

Call `services.AddAvatcadoForTesting(fake)` after application registration to override outbound HTTP. The helper uses a synthetic key, disables retries and never reaches the network. A queue belongs to the test and can be shared across its request scopes. Dispose the queue after the provider and call `AssertDone()` to catch missing or unexpected calls. For transport and retry tests, customize `ConfigurePrimaryHttpMessageHandler` directly.

Use `FakeHandler.Vat`, `Error`, `Fail` or `Respond` to drive deterministic scenarios. See the [validation tests](tests/Avatcado.AspNetCore.Tests/ValidationTests.cs) and [native HTTP tests](tests/Avatcado.AspNetCore.Tests/ApplicationTests.cs). No credentials are needed to run the public suite.

## Support

See the [API documentation](https://docs.avatcado.com), [contribution guide](CONTRIBUTING.md), [changelog](CHANGELOG.md) and [security policy](SECURITY.md). Licensed under [MIT](LICENSE).
