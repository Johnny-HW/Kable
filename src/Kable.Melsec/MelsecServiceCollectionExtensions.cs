namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Engine;
using Kable.Melsec;
using Kable.Melsec.Codecs;
using Kable.Melsec.Protocol;
using Kable.Transports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

public static class MelsecServiceCollectionExtensions
{
    public static IServiceCollection AddKableMelsec(
        this IServiceCollection services,
        Action<MelsecOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.Configure(configure);

        services.AddSingleton<IMelsecPlcClient>(sp =>
        {
            var optionsSnapshot = sp.GetRequiredService<IOptions<MelsecOptions>>();
            var options = optionsSnapshot.Value;
            var logger = sp.GetService<ILogger<MelsecPlcClient>>();

            return new MelsecPlcClient(() => CreateDefaultSession(options), optionsSnapshot, logger);
        });

        return services;
    }

    internal static KableSession<Slmp3EFrame> CreateDefaultSession(MelsecOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int connectTimeoutMs = options.Timeout > TimeSpan.Zero
            ? (int)Math.Min(int.MaxValue, options.Timeout.TotalMilliseconds)
            : 0;
        var factory = new TcpConnectionFactory(options.Host, options.Port, connectTimeoutMs);
        return new KableSession<Slmp3EFrame>(factory, new MelsecSlmpCodec(frameType: options.FrameType));
    }
}
