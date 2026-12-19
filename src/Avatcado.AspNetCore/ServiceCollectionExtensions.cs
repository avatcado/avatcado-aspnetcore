using Avatcado;
using Avatcado.AspNetCore;
using Avatcado.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>ASP.NET Core registration for Avatcado clients, validation and webhook services.</summary>
public static class AvatcadoAspNetCoreExtensions
{
    private const string ClientName = "Avatcado.AspNetCore";

    /// <summary>Bind the supplied configuration section and validate options at startup.</summary>
    /// <returns>The named HTTP client builder for transport customization.</returns>
    public static IHttpClientBuilder AddAvatcado(this IServiceCollection services, IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        services.AddOptions<AvatcadoAspNetOptions>().Bind(section, b => b.ErrorOnUnknownConfiguration = true);
        return Register(services);
    }

    /// <summary>Configure server options and validate them at startup.</summary>
    /// <returns>The named HTTP client builder for transport customization.</returns>
    public static IHttpClientBuilder AddAvatcado(this IServiceCollection services,
        Action<AvatcadoAspNetOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        services.Configure(configure);
        return Register(services);
    }

    /// <summary>Replace the outbound transport with a caller-owned queue of offline responses.</summary>
    /// <remarks>Call after application registration, or use alone for a fresh service collection.</remarks>
    public static IServiceCollection AddAvatcadoForTesting(this IServiceCollection services, FakeHandler fake)
    {
        ArgumentNullException.ThrowIfNull(fake);
        services.RemoveAll<AvatcadoClient>();
        services.RemoveAll<TransportScope>();
        services.AddScoped(_ => new TransportScope(new HttpClient(fake, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan
        }));
        services.PostConfigure<AvatcadoAspNetOptions>(o =>
        {
            o.Enabled = true;
            o.ApiKey = "avat_test_sdk_fixture";
            o.BaseUrl = "https://fixture.invalid";
            o.MaxRetries = 0;
        });
        Register(services);
        return services;
    }

    private static IHttpClientBuilder Register(IServiceCollection services)
    {
        services.AddOptions<AvatcadoAspNetOptions>().ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AvatcadoAspNetOptions>, OptionsValidator>());
        services.TryAddScoped(sp => new TransportScope(sp.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName)));
        services.TryAddScoped(sp =>
        {
            var options = sp.GetRequiredService<IOptionsSnapshot<AvatcadoAspNetOptions>>().Value;
            if (!options.Enabled) throw new InvalidOperationException("Avatcado remote calls are disabled.");
            return new AvatcadoClient(options.ApiKey!, sp.GetRequiredService<TransportScope>().Client,
                options.ToClientOptions());
        });
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<AvatcadoWebhookReader>();
        services.TryAddScoped<IRegistrationValidator>(sp => new RegistrationValidator(
            sp.GetRequiredService<IOptionsSnapshot<AvatcadoAspNetOptions>>().Value,
            sp.GetRequiredService<AvatcadoClient>));
        return services.AddHttpClient(ClientName, http => http.Timeout = Timeout.InfiniteTimeSpan)
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
                UseProxy = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            });
    }

    private sealed class TransportScope(HttpClient client) : IDisposable
    {
        internal HttpClient Client => client;
        public void Dispose() => Client.Dispose();
    }
}
