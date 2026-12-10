namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Engine;
using Kable.Hsms;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Transports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Dependency injection registration extensions for <see cref="IHsmsClient"/>.
/// </summary>
public static class HsmsServiceCollectionExtensions
{
    public static IServiceCollection AddKableHsms(
        this IServiceCollection services,
        Action<HsmsOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure != null)
        {
            services.Configure(configure);
        }
        else
        {
            services.AddOptions<HsmsOptions>();
        }

        services.AddSingleton<IHsmsClient>(sp =>
        {
            var optionsSnapshot = sp.GetRequiredService<IOptions<HsmsOptions>>();
            var options = optionsSnapshot.Value;
            var logger = sp.GetService<ILogger<HsmsClient>>();
            return new HsmsClient(() => CreateDefaultSession(options), optionsSnapshot, logger);
        });

        return services;
    }

    internal static KableSession<HsmsMessage> CreateDefaultSession(HsmsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int connectTimeoutMs = options.T6ControlTimeout > TimeSpan.Zero
            ? (int)Math.Min(int.MaxValue, options.T6ControlTimeout.TotalMilliseconds)
            : 0;
        var factory = new TcpConnectionFactory(options.Host, options.Port, connectTimeoutMs);
        var codec = new HsmsCodec(options.MaxMessageSize, options.T8NetworkIntercharacterTimeout, options.TimeProvider);
        return new KableSession<HsmsMessage>(factory, codec);
    }
}
