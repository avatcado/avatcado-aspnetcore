using System.Net;

namespace Avatcado.AspNetCore;

/// <summary>Explicit remote registration checks. Model validation never invokes this service.</summary>
public interface IRegistrationValidator
{
    /// <summary>Check VAT or GST syntax first, then ask for registration status if enabled.</summary>
    /// <exception cref="AvatcadoException">Authentication, permission or request configuration error.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled the check.</exception>
    Task<RegistrationCheck> CheckVatAsync(string number, VatValidationOptions? options = null,
        string? requestId = null, CancellationToken cancellationToken = default);

    /// <summary>Check EORI syntax first, then ask for customs registration status if enabled.</summary>
    /// <exception cref="AvatcadoException">Authentication, permission or request configuration error.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled the check.</exception>
    Task<RegistrationCheck> CheckEoriAsync(string number, bool? cache = null,
        string? requestId = null, CancellationToken cancellationToken = default);
}

internal sealed class RegistrationValidator(AvatcadoAspNetOptions settings, Func<AvatcadoClient> client)
    : IRegistrationValidator
{
    private readonly bool _enabled = settings.Enabled;
    private readonly bool? _testMode = TestMode(settings.ApiKey);

    private static bool? TestMode(string? key)
    {
        if (key is not { Length: > 10 }) return null;
        return key[..10] switch
        {
            "avat_test_" or "vtly_test_" => true,
            "avat_live_" or "vtly_live_" => false,
            _ => null
        };
    }

    public Task<RegistrationCheck> CheckVatAsync(string number, VatValidationOptions? options = null,
        string? requestId = null, CancellationToken cancellationToken = default) =>
        CheckAsync(NumberFormats.CheckVat(number, out var normalized), "invalid_vat_format", async () =>
        {
            var reply = await client().Vat.ValidateAsync(number, options, requestId, cancellationToken)
                .ConfigureAwait(false);
            var country = normalized[..2];
            var source = country switch
            {
                "GB" => "hmrc",
                "CH" => "bfs",
                "NO" => "brreg",
                "AU" => "abr",
                _ => "vies"
            };
            var matches = reply.Data.VatNumber == normalized && reply.Data.CountryCode == country;
            return Decide(reply.Data.Valid, reply.Meta.RequestId, reply.Meta.Mode, reply.Meta, reply.RateLimit,
                matches, source);
        }, cancellationToken);

    public Task<RegistrationCheck> CheckEoriAsync(string number, bool? cache = null,
        string? requestId = null, CancellationToken cancellationToken = default) =>
        CheckAsync(NumberFormats.CheckEori(number, out var normalized), "invalid_eori_format", async () =>
        {
            var reply = await client().Eori.ValidateAsync(number, cache, requestId, cancellationToken)
                .ConfigureAwait(false);
            var country = normalized[..2];
            var matches = reply.Data.EoriNumber == normalized && reply.Data.CountryCode == country;
            return Decide(reply.Data.Valid, reply.Meta.RequestId, reply.Meta.Mode, reply.Meta, reply.RateLimit,
                matches, country == "GB" ? "hmrc" : "ec_eos");
        }, cancellationToken);

    private async Task<RegistrationCheck> CheckAsync(FormatStatus format, string formatCode,
        Func<Task<RegistrationCheck>> lookup, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (format == FormatStatus.Unsupported) return new(RegistrationStatus.Unsupported);
        if (format != FormatStatus.Recognized) return new(RegistrationStatus.Malformed);
        if (!_enabled) return new(RegistrationStatus.Disabled);
        try
        {
            return await lookup().ConfigureAwait(false);
        }
        catch (AvatcadoValidationException ex) when (ex.StatusCode == HttpStatusCode.UnprocessableEntity &&
            ex.Code == formatCode)
        {
            return Failure(RegistrationStatus.Malformed, ex);
        }
        catch (AvatcadoException ex) when (ex is AvatcadoNetworkException or AvatcadoTimeoutException or
            AvatcadoProtocolException or AvatcadoRateLimitException or AvatcadoUpstreamException)
        {
            return Failure(RegistrationStatus.Unavailable, ex);
        }
    }

    private static RegistrationCheck Failure(RegistrationStatus status, AvatcadoException error) =>
        new(status) { Code = error.Code, RateLimit = error.RateLimit, RequestId = error.RequestId };

    private RegistrationCheck Decide(bool valid, string requestId, string? mode, ValidationSource source,
        RateLimitInfo limits, bool matches, string primary)
    {
        var expectedSource = _testMode switch
        {
            true => mode == "test" && source.Source == "test",
            false => mode is null && source.Source == primary,
            null => false
        };
        var fresh = matches && expectedSource && source is
        { Stale: false, Cached: false, CachedAt: null, SourceStatus: "live" };
        var status = !fresh ? RegistrationStatus.Review :
            valid ? RegistrationStatus.Registered : RegistrationStatus.Unregistered;
        return new(status)
        {
            RequestId = requestId,
            Mode = mode,
            Source = source.Source,
            SourceStatus = source.SourceStatus,
            Cached = source.Cached,
            CachedAt = source.CachedAt,
            Stale = source.Stale,
            RateLimit = limits
        };
    }
}
