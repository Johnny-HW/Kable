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
}
