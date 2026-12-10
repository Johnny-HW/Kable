namespace Kable.EtherNetIp;

using System;

/// <summary>
/// Configuration options for <see cref="EtherNetIpClient"/> Explicit Messaging (TCP 44818).
/// </summary>
public sealed class EtherNetIpOptions
{
    public const ushort DefaultMaxConnectionSize = 500;
    public const ushort LargeMaxConnectionSize = 4002;

    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 44818;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);
    public bool AutoRegisterSession { get; set; } = true;
    public byte[]? RoutePath { get; set; }
    public bool UseConnectedMessaging { get; set; }
    public ushort MaxConnectionSize { get; set; } = DefaultMaxConnectionSize;
    public TimeSpan ConnectionRpi { get; set; } = TimeSpan.FromMilliseconds(100);
}

/// <summary>
/// Helper builders for ODVA CIP Port/Route EPATH segments.
/// </summary>
public static class CipRoutePath
{
    public static byte[] BackplaneSlot(byte slot) => [0x01, slot];

    public static byte[] PortLink(byte port, byte linkAddress) => [(byte)(port & 0x0F), linkAddress];

    public static byte[] Combine(params byte[][] segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        int total = 0;
        for (int i = 0; i < segments.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(segments[i], nameof(segments));
            total += segments[i].Length;
        }

        byte[] combined = new byte[total];
        int offset = 0;
        for (int i = 0; i < segments.Length; i++)
        {
            segments[i].CopyTo(combined.AsSpan(offset));
            offset += segments[i].Length;
        }

        return combined;
    }
}
