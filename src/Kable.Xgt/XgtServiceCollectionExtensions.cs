namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Engine;
using Kable.Transports;
using Kable.Xgt;
using Kable.Xgt.Codecs;
using Kable.Xgt.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Dependency injection registration extensions for <see cref="IXgtClient"/>.
/// </summary>
public static class XgtServiceCollectionExtensions
{
    public static IServiceCollection AddKableXgt(
        this IServiceCollection services,
        Action<XgtOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure != null)
        {
            services.Configure(configure);
        }
        else
        {
            services.AddOptions<XgtOptions>();
        }

        services.AddSingleton<IXgtClient>(sp =>
        {
            var optionsSnapshot = sp.GetRequiredService<IOptions<XgtOptions>>();
            var options = optionsSnapshot.Value;
            var logger = sp.GetService<ILogger<XgtClient>>();
            return new XgtClient(() => CreateDefaultSession(options), optionsSnapshot, logger);
        });

        return services;
    }

    internal static KableSession<XgtFrame> CreateDefaultSession(XgtOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int connectTimeoutMs = options.Timeout > TimeSpan.Zero
            ? (int)Math.Min(int.MaxValue, options.Timeout.TotalMilliseconds)
            : 0;
        var factory = new TcpConnectionFactory(options.Host, options.Port, connectTimeoutMs);
        return new KableSession<XgtFrame>(factory, new XgtCodec(options.MaxFrameSize));
    }
}
