namespace Kable.Modbus.Rtu;

using Kable.Transports;

public sealed partial class ModbusRtuMaster
{
    /// <summary>Creates an RTU-over-TCP master combining <see cref="TcpConnectionFactory"/> and <see cref="Codecs.ModbusRtuMasterCodec"/>.</summary>
    public static ModbusRtuMaster CreateRtuOverTcp(
        string host,
        int port,
        ModbusRtuOptions options,
        TcpTransportOptions? tcpOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");
        }

        ArgumentNullException.ThrowIfNull(options);

        TcpTransportOptions effectiveTcp = tcpOptions ?? new TcpTransportOptions
        {
            ConnectTimeout = options.Timeout > TimeSpan.Zero ? options.Timeout : TimeSpan.Zero
        };

        var factory = new TcpConnectionFactory(host, port, effectiveTcp);
        return new ModbusRtuMaster(factory, options);
    }
}
