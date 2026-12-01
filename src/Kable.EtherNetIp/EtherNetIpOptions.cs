namespace Kable.EtherNetIp;

using System;

/// <summary>
/// Configuration options for <see cref="EtherNetIpClient"/> Explicit Messaging (TCP 44818).
/// </summary>
public sealed class EtherNetIpOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 44818;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);
    public bool AutoRegisterSession { get; set; } = true;
}
