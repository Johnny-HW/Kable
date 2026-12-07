namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Engine;
using Kable.S7;
using Kable.S7.Codecs;
using Kable.S7.Protocol;
using Kable.Transports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Dependency injection registration extensions for <see cref="IS7Client"/>.
/// </summary>
public static class S7ServiceCollectionExtensions
{
    public static IServiceCollection AddKableS7(
        this IServiceCollection services,
        Action<S7Options>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure != null)
        {
            services.Configure(configure);
        }
        else
        {
            services.AddOptions<S7Options>();
        }

        services.AddSingleton<IS7Client>(sp =>
        {
            var optionsSnapshot = sp.GetRequiredService<IOptions<S7Options>>();
            var options = optionsSnapshot.Value;
            var logger = sp.GetService<ILogger<S7Client>>();
            return new S7Client(() => CreateDefaultSession(options), optionsSnapshot, logger);
        });

        return services;
    }

    internal static KableSession<S7Frame> CreateDefaultSession(S7Options options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int connectTimeoutMs = options.Timeout > TimeSpan.Zero
            ? (int)Math.Min(int.MaxValue, options.Timeout.TotalMilliseconds)
            : 0;
        var factory = new TcpConnectionFactory(options.Host, options.Port, connectTimeoutMs);
        return new KableSession<S7Frame>(factory, new S7Codec());
    }
}
