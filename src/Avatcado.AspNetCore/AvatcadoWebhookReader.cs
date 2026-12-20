using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Avatcado.AspNetCore;

/// <summary>Verify bounded, unmodified ASP.NET Core requests before parsing or acting on an event.</summary>
/// <param name="options">Per-request signing secret, timestamp tolerance and body size limit.</param>
/// <param name="timeProvider">Application clock. Register a fixed clock for offline tests.</param>
public sealed class AvatcadoWebhookReader(IOptionsSnapshot<AvatcadoAspNetOptions> options, TimeProvider timeProvider)
{
    /// <summary>Verify the raw request body and return an authenticated, typed event.</summary>
    /// <remarks>Call before model binding. Non-seekable request streams are consumed.</remarks>
    /// <exception cref="WebhookVerificationException">The message is malformed, expired or unauthenticated.</exception>
    /// <exception cref="BadHttpRequestException">The body exceeds the byte limit or disagrees with Content-Length.</exception>
    /// <exception cref="InvalidOperationException">The secret is missing or the request was partially consumed.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled or the sender disconnected.</exception>
    public async Task<WebhookEvent> ReadAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.WebhookSigningSecret))
            throw new InvalidOperationException("Set Avatcado WebhookSigningSecret before receiving notifications.");
        var limit = settings.MaxWebhookBodyBytes;
        if (request.ContentLength > limit) throw TooLarge();
        var body = request.Body;
        if (body.CanSeek && body.Position != 0)
            throw new InvalidOperationException("Read the entire Avatcado request before model binding.");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(
            request.HttpContext.RequestAborted, cancellationToken);
        var token = stop.Token;
        token.ThrowIfCancellationRequested();
        using var raw = new MemoryStream();
        var buffer = new byte[Math.Min(limit + 1, 8192)];
        try
        {
            while (true)
            {
                var chunk = Math.Min(buffer.Length, limit + 1 - (int)raw.Length);
                var count = await body.ReadAsync(buffer.AsMemory(0, chunk), token).ConfigureAwait(false);
                if (count == 0) break;
                if (raw.Length + count > limit) throw TooLarge();
                raw.Write(buffer, 0, count);
            }
            token.ThrowIfCancellationRequested();
            if (request.ContentLength is long declared && declared != raw.Length)
                throw new BadHttpRequestException("The webhook length is inconsistent.", StatusCodes.Status400BadRequest);
            var headers = request.Headers.SelectMany(pair => pair.Value.Select(value =>
                new KeyValuePair<string, string>(pair.Key, value ?? string.Empty)));
            return WebhookVerifier.Verify(raw.GetBuffer().AsSpan(0, (int)raw.Length), headers,
                settings.WebhookSigningSecret, settings.WebhookTolerance, timeProvider.GetUtcNow());
        }
        finally
        {
            if (body.CanSeek) body.Position = 0;
        }
    }

    private static BadHttpRequestException TooLarge() =>
        new("The webhook body exceeds its configured limit.", StatusCodes.Status413PayloadTooLarge);
}
