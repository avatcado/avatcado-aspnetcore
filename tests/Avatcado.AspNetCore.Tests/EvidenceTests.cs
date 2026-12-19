using System.Text.Json;
using Avatcado.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Avatcado.AspNetCore.Tests;

public sealed class EvidenceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string TestCredential = "avat_test_fixture";
    private const string LiveCredential = "avat_live_fixture";

    private static async Task<RegistrationCheck> CheckAsync(string input, string returned, string country,
        string key, string? mode, string? source, bool eori = false, bool? cached = false, bool? stale = false,
        string status = "live", bool valid = false, string? cachedAt = null)
    {
        var data = new Dictionary<string, object>
        {
            [eori ? "eori_number" : "vat_number"] = returned,
            ["country_code"] = country,
            ["requested_at"] = "2026-01-15T12:00:00Z",
            ["valid"] = valid
        };
        var body = JsonSerializer.Serialize(new
        {
            data,
            meta = new { request_id = "trace", mode, source, source_status = status, cached, stale, cached_at = cachedAt }
        });
        using var fake = new FakeHandler().Respond(200, body);
        var services = new ServiceCollection();
        services.AddAvatcado(o => o.ApiKey = key).ConfigurePrimaryHttpMessageHandler(() => fake);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<IRegistrationValidator>();
        var check = eori
            ? await validator.CheckEoriAsync(input, cancellationToken: Token)
            : await validator.CheckVatAsync(input, cancellationToken: Token);
        fake.AssertDone();
        Assert.Equal("trace", check.RequestId);
        Assert.DoesNotContain(key, check.ToString());
        return check;
    }

    [Theory]
    [InlineData("DE111111111", "DE", null, "vies")]
    [InlineData("DE111111111", "DE", "test", "vies")]
    [InlineData("DE111111111", "DE", "test", null)]
    [InlineData("DE111111111", "DE", null, "test")]
    [InlineData("DE222222222", "DE", "test", "test")]
    [InlineData("DE111111111", "NL", "test", "test")]
    public async Task TestCredentialsNeverAcceptUnrelatedOrLiveEvidence(string number, string country,
        string? mode, string? source)
    {
        var result = await CheckAsync("DE111111111", number, country, TestCredential, mode, source);
        Assert.Equal(RegistrationStatus.Review, result.Status);
    }

    [Theory]
    [InlineData("de 111.111.111", "DE111111111", "DE", "vies", false)]
    [InlineData("GB111111111", "GB111111111", "GB", "hmrc", false)]
    [InlineData("CHE-123.456.788 MWST", "CH123456788", "CH", "bfs", false)]
    [InlineData("LI123456788", "CH123456788", "CH", "bfs", false)]
    [InlineData("NO 123 456 785 MVA", "NO123456785", "NO", "brreg", false)]
    [InlineData("ABN 51 824 753 556", "AU51824753556", "AU", "abr", false)]
    [InlineData("GB111111111111", "GB111111111111", "GB", "hmrc", true)]
    [InlineData("NL111111111", "NL111111111", "NL", "ec_eos", true)]
    [InlineData("EL-123", "GR123", "GR", "ec_eos", true)]
    public async Task OnlyTheMatchingPrimaryRegisterCanConfirmALiveAnswer(string input, string number,
        string country, string primary, bool eori)
    {
        var confirmed = await CheckAsync(input, number, country, LiveCredential, null, primary, eori, valid: true);
        Assert.Equal(RegistrationStatus.Registered, confirmed.Status);
        var negative = await CheckAsync(input, number, country, LiveCredential, null, primary, eori);
        Assert.Equal(RegistrationStatus.Unregistered, negative.Status);
        var other = await CheckAsync(input, number, country, LiveCredential, null, "different", eori);
        Assert.Equal(RegistrationStatus.Review, other.Status);
        var simulated = await CheckAsync(input, number, country, LiveCredential, "test", "test", eori, valid: true);
        Assert.Equal(RegistrationStatus.Review, simulated.Status);
    }

    [Theory]
    [InlineData(null, false, "live", null)]
    [InlineData(false, null, "live", null)]
    [InlineData(true, false, "live", null)]
    [InlineData(false, false, "live", "2026-01-15T12:00:00Z")]
    [InlineData(true, false, "cached", "2026-01-15T12:00:00Z")]
    public async Task UncertainCacheEvidenceCannotRejectACustomer(bool? cached, bool? stale, string status, string? cachedAt)
    {
        var result = await CheckAsync("DE111111111", "DE111111111", "DE", LiveCredential, null, "vies",
            cached: cached, stale: stale, status: status, cachedAt: cachedAt);
        Assert.Equal(RegistrationStatus.Review, result.Status);
    }

    [Theory]
    [InlineData("vtly_live_fixture", null, "vies", RegistrationStatus.Unregistered)]
    [InlineData("vtly_test_fixture", "test", "test", RegistrationStatus.Unregistered)]
    [InlineData("opaque", null, "vies", RegistrationStatus.Review)]
    public async Task CredentialModesIncludeLegacyPrefixes(string key, string? mode, string source, RegistrationStatus expected)
    {
        var result = await CheckAsync("DE111111111", "DE111111111", "DE", key, mode, source);
        Assert.Equal(expected, result.Status);
    }
}
