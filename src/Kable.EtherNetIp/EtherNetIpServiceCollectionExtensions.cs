namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Core.Plc;
using Kable.Engine;
using Kable.EtherNetIp;
using Kable.EtherNetIp.Codecs;
using Kable.EtherNetIp.Protocol;
using Kable.Transports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Dependency injection registration extensions for <see cref="IEtherNetIpClient"/>.
/// </summary>
public static class EtherNetIpServiceCollectionExtensions
{
    public static IServiceCollection AddKableEtherNetIp(
        this IServiceCollection services,
        Action<EtherNetIpOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (configure != null)
        {
            services.Configure(configure);
        }
        else
        {
            services.AddOptions<EtherNetIpOptions>();
        }

        services.AddSingleton<IEtherNetIpClient>(sp =>
        {
            var optionsSnapshot = sp.GetRequiredService<IOptions<EtherNetIpOptions>>();
            var options = optionsSnapshot.Value;
            var logger = sp.GetService<ILogger<EtherNetIpClient>>();
            return new EtherNetIpClient(() => CreateDefaultSession(options), optionsSnapshot, logger);
        });

        services.AddSingleton<IPlcTagAccessor>(sp =>
            new EtherNetIpPlcTagAccessor(sp.GetRequiredService<IEtherNetIpClient>()));

        return services;
    }

    internal static KableSession<EipFrame> CreateDefaultSession(EtherNetIpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int connectTimeoutMs = options.Timeout > TimeSpan.Zero
            ? (int)Math.Min(int.MaxValue, options.Timeout.TotalMilliseconds)
            : 0;
        var factory = new TcpConnectionFactory(options.Host, options.Port, connectTimeoutMs);
        return new KableSession<EipFrame>(factory, new EtherNetIpCodec());
    }
}
