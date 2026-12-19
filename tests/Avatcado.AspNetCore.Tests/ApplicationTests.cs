using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using Avatcado.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Avatcado.AspNetCore.Tests;

[ApiController, Route("/checkout")]
public sealed class CheckoutController(IRegistrationValidator validator) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Submit(CompanyInput company, CancellationToken token)
    {
        var result = await validator.CheckVatAsync(company.Number, cancellationToken: token);
        return result.Status switch
        {
            RegistrationStatus.Registered => Ok(),
            RegistrationStatus.Unregistered => UnprocessableEntity(),
            _ => Accepted()
        };
    }

    public sealed class CompanyInput
    {
        [Required, VatNumber]
        public string Number { get; set; } = "";

        [EoriNumber]
        public string? CustomsId { get; set; }
    }
}

public sealed class ApplicationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ModelBindingAndExplicitValidationProduceDistinctResponses()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddRouting();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(CheckoutController).Assembly);
        using var fake = new FakeHandler().Vat("DE111111111").Vat("DE111111111", false).Fail();
        builder.Services.AddAvatcadoForTesting(fake);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync(Token);
        using var client = app.GetTestClient();
        using var localFailure = await client.PostAsJsonAsync("/checkout", new { number = "DE123" }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, localFailure.StatusCode);
        var company = new { number = "DE111111111" };
        using var customs = await client.PostAsJsonAsync("/checkout", new { company.number, customsId = "GB123" }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, customs.StatusCode);
        Assert.Empty(fake.Requests);
        using var ok = await client.PostAsJsonAsync("/checkout", company, Token);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using var negative = await client.PostAsJsonAsync("/checkout", company, Token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, negative.StatusCode);
        using var outage = await client.PostAsJsonAsync("/checkout", company, Token);
        Assert.Equal(HttpStatusCode.Accepted, outage.StatusCode);
        fake.AssertDone();
    }

    [Fact]
    public async Task RequestBodyInTheHttpPipelineIsBoundedAndVerifiedBeforeBinding()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddRouting();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAvatcado(o =>
        {
            o.Enabled = false;
            o.WebhookSigningSecret = "whsec_synthetic";
            o.MaxWebhookBodyBytes = 10;
        });
        await using var app = builder.Build();
        app.MapPost("/events", async (HttpRequest request, AvatcadoWebhookReader reader, CancellationToken token) =>
        {
            try
            {
                await reader.ReadAsync(request, token);
                return Results.NoContent();
            }
            catch (WebhookVerificationException) { return Results.BadRequest(); }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException error) { return Results.StatusCode(error.StatusCode); }
        });
        await app.StartAsync(Token);
        using var client = app.GetTestClient();
        using var invalid = await client.PostAsync("/events", new StringContent("{}"), Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var oversized = await client.PostAsync("/events", new StringContent("01234567890"), Token);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelDuringAnActiveCallOrExhaustTheBudget(bool caller)
    {
        using var slow = new DelayedHandler();
        var services = new ServiceCollection();
        services.AddAvatcado(o =>
        {
            o.ApiKey = "avat_test_sdk_fixture";
            o.Timeout = TimeSpan.FromSeconds(10);
            if (!caller) o.TotalTimeout = TimeSpan.FromMilliseconds(100);
        }).ConfigurePrimaryHttpMessageHandler(() => slow);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<IRegistrationValidator>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var call = validator.CheckVatAsync("DE111111111", cancellationToken: cancel.Token);
        await slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(3), Token);
        if (caller)
        {
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        }
        else
        {
            var result = await call;
            Assert.Equal(RegistrationStatus.Unavailable, result.Status);
            Assert.Equal("timeout", result.Code);
        }
        await slow.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3), Token);
    }

    [Fact]
    public async Task HttpClientFactoryDoesNotLogCustomerData()
    {
        var services = new ServiceCollection();
        using var logs = new DiagnosticLog();
        services.AddLogging(options => options.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        using var fake = new FakeHandler().Vat("DE111111111");
        services.AddAvatcado(o => o.ApiKey = "sensitive_key").ConfigurePrimaryHttpMessageHandler(() => fake);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<AvatcadoClient>();
        await client.Vat.ValidateAsync("DE111111111", cancellationToken: Token);
        fake.AssertDone();
        foreach (var message in logs.Messages)
        {
            Assert.DoesNotContain("sensitive_key", message);
            Assert.DoesNotContain("DE111111111", message);
            Assert.DoesNotContain("/v1/validate", message);
        }
    }

    [Fact]
    public async Task ReloadChangesTheNextScopeAndDoesNotMutateInFlightOptions()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Avatcado:Enabled"] = "false"
        }).Build();
        using var fake = new FakeHandler().Vat("DE111111111");
        var services = new ServiceCollection();
        services.AddAvatcado(config.GetSection("Avatcado")).ConfigurePrimaryHttpMessageHandler(() => fake);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var first = provider.CreateScope();
        var previous = first.ServiceProvider.GetRequiredService<IRegistrationValidator>();
        config["Avatcado:ApiKey"] = "avat_test_sdk_fixture";
        config["Avatcado:Enabled"] = "true";
        config.Reload();
        using var next = provider.CreateScope();
        var current = next.ServiceProvider.GetRequiredService<IRegistrationValidator>();
        Assert.Equal(RegistrationStatus.Disabled,
            (await previous.CheckVatAsync("DE111111111", cancellationToken: Token)).Status);
        Assert.Equal(RegistrationStatus.Registered,
            (await current.CheckVatAsync("DE111111111", cancellationToken: Token)).Status);
        fake.AssertDone();
    }

    private sealed class DelayedHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return new HttpResponseMessage();
            }
            finally
            {
                if (token.IsCancellationRequested) Cancelled.TrySetResult();
            }
        }
    }

    private sealed class DiagnosticLog : ILoggerProvider, ILogger
    {
        public ConcurrentBag<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
