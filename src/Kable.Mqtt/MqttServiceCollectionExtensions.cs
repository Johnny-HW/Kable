namespace Microsoft.Extensions.DependencyInjection;

using System;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Kable.Mqtt;

public static class MqttServiceCollectionExtensions
{
    public static IServiceCollection AddKableMqttPublisher(
        this IServiceCollection services,
        Action<MqttOptions> configure)
    {
        services.Configure(configure);

        services.AddSingleton<IMqttTelemetryPublisher>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<MqttOptions>>();
            var logger = sp.GetService<ILogger<MqttTelemetryPublisher>>();

            return MqttTelemetryPublisher.CreateOwned(options, logger);
        });

        return services;
    }
}
