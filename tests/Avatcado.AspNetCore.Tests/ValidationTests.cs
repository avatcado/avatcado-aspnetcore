using Avatcado.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Avatcado.AspNetCore.Tests;

public sealed class ValidationTests : IDisposable
{
    private readonly FakeHandler _fake = new();
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;
    private readonly IRegistrationValidator _validator;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValidationTests()
    {
        var services = new ServiceCollection();
        services.AddAvatcadoForTesting(_fake);
        _provider = services.BuildServiceProvider(validateScopes: true);
        _scope = _provider.CreateScope();
        _validator = _scope.ServiceProvider.GetRequiredService<IRegistrationValidator>();
    }

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
        _fake.Dispose();
        _fake.AssertDone();
    }

    [Theory]
    [InlineData("DE123", RegistrationStatus.Malformed)]
    [InlineData("ZZ999", RegistrationStatus.Unsupported)]
    [InlineData("", RegistrationStatus.Malformed)]
    public async Task FormatFailuresStayLocal(string vat, RegistrationStatus outcome)
    {
        Assert.Equal(outcome, (await _validator.CheckVatAsync(vat, cancellationToken: Token)).Status);
        Assert.Empty(_fake.Requests);
    }

    [Theory]
    [InlineData("live", false, true, RegistrationStatus.Registered)]
    [InlineData("live", false, false, RegistrationStatus.Unregistered)]
    [InlineData("cached", false, false, RegistrationStatus.Review)]
    [InlineData("cached", true, false, RegistrationStatus.Review)]
    [InlineData("unavailable", true, true, RegistrationStatus.Review)]
    [InlineData("fallback", false, false, RegistrationStatus.Review)]
    [InlineData("future", false, true, RegistrationStatus.Review)]
    public async Task DistinguishFreshAnswersFromUncertainResults(string sourceStatus, bool stale,
        bool valid, RegistrationStatus status)
    {
        _fake.Vat("DE111111111", valid, sourceStatus, stale);
        var check = await _validator.CheckVatAsync("DE111111111",
            new VatValidationOptions { Cache = false, Fallback = false }, "trace-42", Token);
        Assert.Equal(status, check.Status);
        Assert.Equal("offline", check.RequestId);
        Assert.Equal("test", check.Source);
        Assert.Equal("test", check.Mode);
        Assert.Equal(sourceStatus, check.SourceStatus);
        Assert.Equal(stale, check.Stale);
        Assert.NotNull(check.RateLimit);
        var request = Assert.Single(_fake.Requests);
        Assert.Equal("trace-42", request.RequestId);
        Assert.EndsWith("cache=false&fallback=false", request.PathAndQuery, StringComparison.Ordinal);
        Assert.DoesNotContain("DE111111111", check.ToString());
    }

    [Fact]
    public async Task EoriIncludesCacheAndTraceWithoutInventingFreshness()
    {
        _fake.Respond(200, """
            {"data":{"eori_number":"GB111111111111","valid":false,"company":null,"country_code":"GB",
            "requested_at":"2026-03-04T00:00:00Z"},"meta":{"request_id":"uk","source_status":"live"}}
            """);
        var check = await _validator.CheckEoriAsync("GB111111111111", false, "trace-43", Token);
        Assert.Equal(RegistrationStatus.Review, check.Status);
        Assert.Null(check.Stale);
        Assert.Equal("uk", check.RequestId);
        Assert.Equal("trace-43", Assert.Single(_fake.Requests).RequestId);
        Assert.EndsWith("cache=false", _fake.Requests[0].PathAndQuery, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(429, "rate_limit_exceeded")]
    [InlineData(429, "burst_limit_exceeded")]
    [InlineData(503, "upstream_unavailable")]
    public async Task DeferredRegistrationIsNotARejection(int status, string code)
    {
        _fake.Error(status, code, new Dictionary<string, string> { ["Retry-After"] = "9" });
        var result = await _validator.CheckVatAsync("DE111111111", cancellationToken: Token);
        Assert.Equal(RegistrationStatus.Unavailable, result.Status);
        Assert.Equal("offline", result.RequestId);
        Assert.Equal(code, result.Code);
        Assert.Equal(TimeSpan.FromSeconds(9), result.RateLimit?.RetryAfter);
    }

    [Fact]
    public async Task NetworkAndProtocolErrorsDefer()
    {
        _fake.Fail().Respond(200, "{}");
        var result = await _validator.CheckVatAsync("DE111111111", cancellationToken: Token);
        Assert.Equal(RegistrationStatus.Unavailable, result.Status);
        Assert.Equal("network_error", result.Code);
        var eori = await _validator.CheckEoriAsync("GB111111111111", cancellationToken: Token);
        Assert.Equal(RegistrationStatus.Unavailable, eori.Status);
        Assert.Equal("parse_error", eori.Code);
    }

    [Fact]
    public async Task ServerFormatCodeOnlyAppliesToItsOwnNumber()
    {
        _fake.Error(422, "invalid_vat_format").Error(422, "invalid_eori_format")
            .Error(422, "invalid_requester_vat_format").Error(400, "invalid_eori_format");
        Assert.Equal(RegistrationStatus.Malformed,
            (await _validator.CheckVatAsync("DE111111111", cancellationToken: Token)).Status);
        Assert.Equal(RegistrationStatus.Malformed,
            (await _validator.CheckEoriAsync("GB111111111111", cancellationToken: Token)).Status);
        await Assert.ThrowsAsync<AvatcadoValidationException>(() =>
            _validator.CheckVatAsync("DE111111111", cancellationToken: Token));
        await Assert.ThrowsAsync<AvatcadoValidationException>(() =>
            _validator.CheckEoriAsync("GB111111111111", cancellationToken: Token));
    }

    [Fact]
    public async Task CredentialsAndCallerCancellationPropagate()
    {
        _fake.Error(401, "unauthorized");
        await Assert.ThrowsAsync<AvatcadoAuthenticationException>(() =>
            _validator.CheckVatAsync("DE111111111", cancellationToken: Token));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _validator.CheckEoriAsync("GB111111111111", cancellationToken: stop.Token));
    }
}
