using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Avatcado.AspNetCore;

/// <summary>Server options read once per scope. Use a secret provider for keys and signing secrets.</summary>
public sealed class AvatcadoAspNetOptions : AvatcadoModel
{
    /// <summary>Allow explicit remote calls. Set to false to run only local checks or receive webhooks.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Server API credential, required when enabled.</summary>
    [JsonIgnore]
    public string? ApiKey { get; set; }

    /// <summary>Trusted HTTPS origin. Numeric loopback HTTP is supported for tests.</summary>
    public string BaseUrl { get; set; } = "https://api.avatcado.com";

    /// <summary>Time budget per attempt. Defaults to 10 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Optional hard limit across attempts and delays.</summary>
    public TimeSpan? TotalTimeout { get; set; }

    /// <summary>Number of additional SDK attempts for eligible failures, from zero to five.</summary>
    public int MaxRetries { get; set; }

    /// <summary>Refuse retries with a longer delay. Defaults to one minute.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Separate webhook signing secret. Required only by the webhook reader.</summary>
    [JsonIgnore]
    public string? WebhookSigningSecret { get; set; }

    /// <summary>Maximum callback timestamp difference from the server clock. Defaults to five minutes.</summary>
    public TimeSpan WebhookTolerance { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Maximum raw webhook bytes, between one byte and eight MiB. Defaults to one MiB.</summary>
    public int MaxWebhookBodyBytes { get; set; } = 1024 * 1024;

    internal AvatcadoOptions ToClientOptions() => new()
    {
        BaseUrl = new(BaseUrl),
        Timeout = Timeout,
        TotalTimeout = TotalTimeout,
        MaxRetries = MaxRetries,
        MaxRetryDelay = MaxRetryDelay
    };
}

internal sealed class OptionsValidator : IValidateOptions<AvatcadoAspNetOptions>
{
    public ValidateOptionsResult Validate(string? name, AvatcadoAspNetOptions options)
    {
        if (name is not null && name != Options.DefaultName) return ValidateOptionsResult.Skip;
        var errors = new List<string>();
        var day = TimeSpan.FromDays(1);
        if (options.Enabled && (string.IsNullOrEmpty(options.ApiKey) ||
            options.ApiKey.Any(c => c is < '!' or > '~')))
            errors.Add("Avatcado ApiKey requires a server credential without whitespace.");
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) ||
            uri.UserInfo != "" || uri.Host == "" || uri.Port == 0 || uri.AbsolutePath != "/" ||
            uri.Query != "" || uri.Fragment != "" || uri.OriginalString.Contains('\\') ||
            uri.OriginalString.Any(char.IsWhiteSpace) ||
            !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.Host is "127.0.0.1" or "[::1]")))
            errors.Add("Avatcado BaseUrl must be an HTTPS origin or numeric loopback URL.");
        if (options.Timeout <= TimeSpan.Zero || options.Timeout > day)
            errors.Add("Avatcado Timeout must be positive and at most one day.");
        if (options.TotalTimeout is { } total && (total <= TimeSpan.Zero || total > day))
            errors.Add("Avatcado TotalTimeout must be positive and at most one day.");
        if (options.MaxRetries is < 0 or > 5)
            errors.Add("Avatcado MaxRetries must be between zero and five.");
        if (options.MaxRetryDelay < TimeSpan.Zero || options.MaxRetryDelay > day)
            errors.Add("Avatcado MaxRetryDelay must be between zero and one day.");
        if (options.WebhookSigningSecret is { } secret && string.IsNullOrWhiteSpace(secret))
            errors.Add("Avatcado WebhookSigningSecret cannot be blank.");
        if (options.WebhookTolerance < TimeSpan.Zero || options.WebhookTolerance > TimeSpan.FromMinutes(15))
            errors.Add("Avatcado WebhookTolerance must be between zero and fifteen minutes.");
        if (options.MaxWebhookBodyBytes is < 1 or > 8 * 1024 * 1024)
            errors.Add("Avatcado MaxWebhookBodyBytes must be between one byte and eight MiB.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
