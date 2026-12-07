namespace Kable.Xgt;

using System;
using Kable.Xgt.Codecs;
using Kable.Xgt.Protocol;

/// <summary>
/// Configuration options for <see cref="XgtClient"/> FEnet TCP/IP communication (default port 2004).
/// </summary>
public sealed class XgtOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = XgtProtocolConstants.DefaultPort;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);
    public XgtCpuInfo CpuInfo { get; set; } = XgtCpuInfo.Xgk;
    public ushort PlcInfo { get; set; }
    public byte FEnetPosition { get; set; }
    public int MaxFrameSize { get; set; } = XgtCodec.DefaultMaxFrameSize;
}
