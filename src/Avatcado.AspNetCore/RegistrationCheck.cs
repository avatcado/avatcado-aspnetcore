namespace Avatcado.AspNetCore;

/// <summary>Actionable outcomes of a registration check. Only Unregistered denotes a fresh negative answer.</summary>
public enum RegistrationStatus
{
    /// <summary>Cached, fallback, mismatched and incomplete replies need review.</summary>
    Review,
    /// <summary>The format is invalid for this jurisdiction.</summary>
    Malformed,
    /// <summary>The SDK does not recognize this jurisdiction.</summary>
    Unsupported,
    /// <summary>The application disabled remote validation.</summary>
    Disabled,
    /// <summary>The provider, transport or request allowance prevented verification.</summary>
    Unavailable,
    /// <summary>A fresh positive result. Test mode simulates this outcome.</summary>
    Registered,
    /// <summary>A fresh negative result. Test mode simulates this outcome.</summary>
    Unregistered
}

/// <summary>Registration decision and provenance, excluding the submitted number and company details.</summary>
/// <param name="status">Outcome for the application to handle.</param>
public sealed class RegistrationCheck(RegistrationStatus status) : AvatcadoModel
{
    /// <summary>Decision including local validation and operational states.</summary>
    public RegistrationStatus Status { get; } = status;

    /// <summary>API request ID for diagnostics, if available.</summary>
    public string? RequestId { get; init; }

    /// <summary>Machine-readable API or transport error code.</summary>
    public string? Code { get; init; }

    /// <summary>Remaining allowance and optional retry guidance.</summary>
    public RateLimitInfo? RateLimit { get; init; }

    /// <summary>API mode. A test answer is simulated.</summary>
    public string? Mode { get; init; }

    /// <summary>Source of this answer.</summary>
    public string? Source { get; init; }

    /// <summary>Freshness and fallback status from the provider.</summary>
    public string? SourceStatus { get; init; }

    /// <summary>Whether the answer was read from cache.</summary>
    public bool? Cached { get; init; }

    /// <summary>Cache write instant if supplied.</summary>
    public DateTimeOffset? CachedAt { get; init; }

    /// <summary>Whether the response is stale. Missing freshness triggers review.</summary>
    public bool? Stale { get; init; }
}
