namespace Microsoft.Extensions.DependencyInjection;

using System;
using Kable.Engine;
using Kable.Modbus;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Kable.Modbus.Rtu;
using Kable.Transports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

public static class ModbusServiceCollectionExtensions
{
    /// <summary>Registers one RTU bus. Resolve ModbusRtuMaster when TCP and RTU coexist.</summary>
    public static IServiceCollection AddKableModbusRtu(this IServiceCollection services, Action<ModbusRtuOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.Configure(configure);
        services.AddSingleton<ModbusRtuMaster>(sp => new ModbusRtuMaster(sp.GetRequiredService<IOptions<ModbusRtuOptions>>().Value));
        services.AddSingleton<IModbusCoilMaster>(sp => sp.GetRequiredService<ModbusRtuMaster>());
        services.AddSingleton<IModbusMaster>(sp => sp.GetRequiredService<ModbusRtuMaster>());
        return services;
    }

    public static IServiceCollection AddKableModbusTcp(
        this IServiceCollection services,
        Action<ModbusTcpOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.Configure(configure);

        services.AddSingleton<IModbusCoilMaster>(sp =>
        {
            var optionsSnapshot = sp.GetRequiredService<IOptions<ModbusTcpOptions>>();
            var options = optionsSnapshot.Value;
            var logger = sp.GetService<ILogger<ModbusTcpMaster>>();

            return new ModbusTcpMaster(() => CreateDefaultSession(options), optionsSnapshot, logger);
        });
        services.AddSingleton<IModbusMaster>(sp => sp.GetRequiredService<IModbusCoilMaster>());

        return services;
    }

    internal static KableSession<ModbusTcpMessage> CreateDefaultSession(ModbusTcpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int connectTimeoutMs = options.Timeout > TimeSpan.Zero
            ? (int)Math.Min(int.MaxValue, options.Timeout.TotalMilliseconds)
            : 0;
        var factory = new TcpConnectionFactory(options.Host, options.Port, connectTimeoutMs);
        return new KableSession<ModbusTcpMessage>(factory, new ModbusTcpCodec());
    }
}
