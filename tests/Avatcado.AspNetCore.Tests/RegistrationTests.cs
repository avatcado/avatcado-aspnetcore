using Avatcado.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;

namespace Avatcado.AspNetCore.Tests;

public sealed class RegistrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConfigurationBindsAndClientHasRequestScope()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Avatcado:ApiKey"] = "avat_test_sdk_fixture",
            ["Avatcado:BaseUrl"] = "https://fixture.invalid",
            ["Avatcado:Timeout"] = "00:00:02",
            ["Avatcado:MaxRetries"] = "1",
            ["Avatcado:TotalTimeout"] = "00:00:04"
        }).Build();

        using var fake = new FakeHandler().Error(429, "burst_limit_exceeded",
            new Dictionary<string, string> { ["Retry-After"] = "0" }).Vat("DE111111111");
        var services = new ServiceCollection();
        services.AddAvatcado(config.GetSection("Avatcado")).ConfigurePrimaryHttpMessageHandler(() => fake);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var client = first.ServiceProvider.GetRequiredService<AvatcadoClient>();
        Assert.Same(client, first.ServiceProvider.GetRequiredService<AvatcadoClient>());
        Assert.NotSame(client, second.ServiceProvider.GetRequiredService<AvatcadoClient>());
        var options = first.ServiceProvider.GetRequiredService<IOptionsSnapshot<AvatcadoAspNetOptions>>().Value;
        Assert.Equal(1, options.MaxRetries);
        Assert.Equal(TimeSpan.FromSeconds(2), options.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(4), options.TotalTimeout);
        Assert.DoesNotContain("avat_test", options.ToString());
        var reply = await client.Vat.ValidateAsync("DE111111111", cancellationToken: Token);
        Assert.True(reply.Data.Valid);
        Assert.Equal(2, fake.Requests.Count);
        fake.AssertDone();
        first.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            client.Vat.ValidateAsync("DE111111111", cancellationToken: Token));
    }

    [Fact]
    public async Task DisabledRemoteNeedsNoKeyOrHttp()
    {
        var services = new ServiceCollection();
        services.AddAvatcado(o => o.Enabled = false)
            .ConfigurePrimaryHttpMessageHandler(() => throw new InvalidOperationException("No HTTP"));
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<IRegistrationValidator>();
        Assert.Equal(RegistrationStatus.Disabled,
            (await validator.CheckVatAsync("DE111111111", cancellationToken: Token)).Status);
        Assert.Equal(RegistrationStatus.Malformed,
            (await validator.CheckEoriAsync("!", cancellationToken: Token)).Status);
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<AvatcadoClient>());
    }

    [Fact]
    public async Task StartupValidationRejectsMissingKey()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddAvatcado(_ => { });
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Token));
        Assert.Contains("ApiKey", error.Message);
    }

    [Theory]
    [InlineData("key")]
    [InlineData("uri")]
    [InlineData("path")]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("budget")]
    [InlineData("retries")]
    [InlineData("delay")]
    [InlineData("skew")]
    [InlineData("bytes")]
    [InlineData("secret")]
    public void InvalidConfigurationFailsWithSafeDiagnostics(string field)
    {
        var services = new ServiceCollection();
        services.AddAvatcado(o =>
        {
            o.ApiKey = "sensitive_key";
            switch (field)
            {
                case "key": o.ApiKey += " "; break;
                case "uri": o.BaseUrl = "https://foo:sensitive_key@fixture.invalid"; break;
                case "path": o.BaseUrl = "https://fixture.invalid/v1"; break;
                case "http": o.BaseUrl = "http://example.org"; break;
                case "timeout": o.Timeout = TimeSpan.Zero; break;
                case "budget": o.TotalTimeout = TimeSpan.Zero; break;
                case "retries": o.MaxRetries = 6; break;
                case "delay": o.MaxRetryDelay = TimeSpan.FromMilliseconds(-1); break;
                case "skew": o.WebhookTolerance = TimeSpan.FromDays(2); break;
                case "bytes": o.MaxWebhookBodyBytes = 0; break;
                case "secret": o.WebhookSigningSecret = " "; break;
            }
        });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var error = Assert.Throws<OptionsValidationException>(() =>
            scope.ServiceProvider.GetRequiredService<AvatcadoClient>());
        Assert.DoesNotContain("sensitive_key", error.ToString());
    }

    [Fact]
    public async Task TestOverrideReplacesTransportAndUsesOnlyFakeKey()
    {
        var services = new ServiceCollection();
        services.AddAvatcado(o => o.ApiKey = "sensitive_key")
            .ConfigurePrimaryHttpMessageHandler(() => throw new InvalidOperationException("Unexpected HTTP"));
        using var fake = new FakeHandler().Vat("DE111111111");
        services.AddAvatcadoForTesting(fake);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<AvatcadoAspNetOptions>>().Value;
        Assert.Equal("avat_test_sdk_fixture", options.ApiKey);
        Assert.DoesNotContain("sensitive_key", System.Text.Json.JsonSerializer.Serialize(options));
        var client = scope.ServiceProvider.GetRequiredService<AvatcadoClient>();
        Assert.True((await client.Vat.ValidateAsync("DE111111111", cancellationToken: Token)).Data.Valid);
        fake.AssertDone();
    }

    [Fact]
    public void CustomValidatorWins()
    {
        var services = new ServiceCollection();
        services.AddScoped<IRegistrationValidator, CustomValidator>();
        services.AddAvatcado(o => o.Enabled = false);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.IsType<CustomValidator>(scope.ServiceProvider.GetRequiredService<IRegistrationValidator>());
    }

    private sealed class CustomValidator : IRegistrationValidator
    {
        public Task<RegistrationCheck> CheckVatAsync(string number, VatValidationOptions? options = null,
            string? requestId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RegistrationCheck(RegistrationStatus.Review));

        public Task<RegistrationCheck> CheckEoriAsync(string number, bool? cache = null,
            string? requestId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RegistrationCheck(RegistrationStatus.Review));
    }
}
