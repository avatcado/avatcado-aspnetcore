using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Avatcado.AspNetCore.Tests;

public sealed class WebhookTests
{
    private const string Secret = "whsec_synthetic";
    private const string Payload = """
        {"event":"test", "created_at":"2026-03-04T00:00:00Z","data":{"message":"café ok"}}
        """;

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1760000000);
    }

    private static ServiceProvider Build(int bytes = 4096, string? secret = Secret)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new Clock());
        services.AddAvatcado(o =>
        {
            o.Enabled = false;
            o.WebhookSigningSecret = secret;
            o.MaxWebhookBodyBytes = bytes;
        });
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static HttpRequest SignedRequest(string content = Payload)
    {
        var request = new DefaultHttpContext().Request;
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(content));
        var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes("1760000000." + Payload));
        request.Headers["X-Avatcado-Timestamp"] = "1760000000";
        request.Headers["X-Avatcado-Signature"] = "sha256=" + Convert.ToHexStringLower(digest);
        return request;
    }

    [Fact]
    public async Task RawBodyIsVerifiedAndSeekableRequestIsRestored()
    {
        using var provider = Build(Encoding.UTF8.GetByteCount(Payload));
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<AvatcadoWebhookReader>();
        var request = SignedRequest();
        var message = Assert.IsType<WebhookTestEvent>(await reader.ReadAsync(request, TestContext.Current.CancellationToken));
        Assert.Equal("café ok", message.Data.Message);
        Assert.Equal(0, request.Body.Position);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BodyLimitAppliesWithOrWithoutContentLength(bool declare)
    {
        using var provider = Build(Encoding.UTF8.GetByteCount(Payload) - 1);
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<AvatcadoWebhookReader>();
        var request = SignedRequest();
        if (declare) request.ContentLength = request.Body.Length;
        var error = await Assert.ThrowsAsync<BadHttpRequestException>(() =>
            reader.ReadAsync(request, TestContext.Current.CancellationToken));
        Assert.Equal(413, error.StatusCode);
        Assert.Equal(0, request.Body.Position);
    }

    [Theory]
    [InlineData("body")]
    [InlineData("duplicate")]
    [InlineData("timestamp")]
    [InlineData("missing")]
    public async Task RejectsAmbiguousOrUnauthenticatedData(string mutation)
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<AvatcadoWebhookReader>();
        var request = SignedRequest(mutation == "body" ? Payload + " " : Payload);
        if (mutation == "duplicate") request.Headers.Append("X-Avatcado-Timestamp", "1760000000");
        if (mutation == "timestamp") request.Headers["X-Avatcado-Timestamp"] = "1759999699";
        if (mutation == "missing") request.Headers.Remove("X-Avatcado-Signature");
        var error = await Assert.ThrowsAsync<WebhookVerificationException>(() =>
            reader.ReadAsync(request, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("café", error.ToString());
        Assert.DoesNotContain(Secret, error.ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task DeclaredLengthMustMatchTheSignedBody(int offset)
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<AvatcadoWebhookReader>();
        var request = SignedRequest();
        request.ContentLength = request.Body.Length + offset;
        var error = await Assert.ThrowsAsync<BadHttpRequestException>(() =>
            reader.ReadAsync(request, TestContext.Current.CancellationToken));
        Assert.Equal(400, error.StatusCode);
        Assert.Equal(0, request.Body.Position);
    }

    [Fact]
    public async Task MissingSecretCannotAcceptUnsignedMessages()
    {
        using var provider = Build(secret: null);
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<AvatcadoWebhookReader>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadAsync(SignedRequest(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PartialInputIsRejected()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<AvatcadoWebhookReader>();
        var request = SignedRequest(" " + Payload);
        request.Body.Position = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadAsync(request, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClientDisconnectAndCallerCancellationBothCancelReads(bool disconnect)
    {
        using var provider = Build();
        using var scope = provider.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<AvatcadoWebhookReader>();
        var request = SignedRequest();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        if (disconnect) request.HttpContext.RequestAborted = cancel.Token;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.ReadAsync(request, disconnect ? TestContext.Current.CancellationToken : cancel.Token));
    }
}
