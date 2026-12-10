namespace Kable.S7;

using System;
using Kable.S7.Protocol;

/// <summary>
/// Configuration options for <see cref="S7Client"/> (RFC1006 ISO-on-TCP, port 102).
/// </summary>
public sealed class S7Options
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = S7ProtocolConstants.DefaultPort;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);
    public int Rack { get; set; }
    public int Slot { get; set; } = 1;
    public S7ConnectionType ConnectionType { get; set; } = S7ConnectionType.Pg;
    public ushort? LocalTsap { get; set; }
    public ushort? RemoteTsap { get; set; }
    public ushort PduSize { get; set; } = S7ProtocolConstants.DefaultPduSize;
    public ushort MaxAmqCalling { get; set; } = 1;
    public ushort MaxAmqCalled { get; set; } = 1;

    /// <summary>
    /// Creates an <see cref="S7Options"/> preset configured for the specified Siemens CPU family.
    /// </summary>
    public static S7Options ForCpu(
        S7CpuType cpu,
        string host,
        int port = S7ProtocolConstants.DefaultPort,
        int? rack = null,
        int? slot = null,
        S7ConnectionType? connectionType = null,
        TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        var options = cpu switch
        {
            S7CpuType.S7_300 => new S7Options
            {
                Rack = rack ?? 0,
                Slot = slot ?? 2,
                ConnectionType = connectionType ?? S7ConnectionType.Pg,
                PduSize = S7ProtocolConstants.DefaultPduSize
            },
            S7CpuType.S7_400 => new S7Options
            {
                Rack = rack ?? 0,
                Slot = slot ?? 3,
                ConnectionType = connectionType ?? S7ConnectionType.Pg,
                PduSize = S7ProtocolConstants.DefaultPduSize
            },
            S7CpuType.S7_1200 => new S7Options
            {
                Rack = rack ?? 0,
                Slot = slot ?? 1,
                ConnectionType = connectionType ?? S7ConnectionType.Pg,
                PduSize = 240
            },
            S7CpuType.S7_1500 => new S7Options
            {
                Rack = rack ?? 0,
                Slot = slot ?? 1,
                ConnectionType = connectionType ?? S7ConnectionType.Pg,
                PduSize = 960
            },
            S7CpuType.S7_200Smart => new S7Options
            {
                Rack = rack ?? 0,
                Slot = slot ?? 0,
                ConnectionType = connectionType ?? S7ConnectionType.Basic,
                LocalTsap = 0x1000,
                RemoteTsap = 0x1001,
                PduSize = 240
            },
            S7CpuType.Logo8 => new S7Options
            {
                Rack = rack ?? 0,
                Slot = slot ?? 0,
                ConnectionType = connectionType ?? S7ConnectionType.Basic,
                LocalTsap = 0x0200,
                RemoteTsap = 0x0200,
                PduSize = 240
            },
            _ => throw new ArgumentOutOfRangeException(nameof(cpu), cpu, "Unsupported S7 CPU type.")
        };

        options.Host = host;
        options.Port = port;
        if (timeout is { } configuredTimeout)
        {
            options.Timeout = configuredTimeout;
        }

        return options;
    }
}
