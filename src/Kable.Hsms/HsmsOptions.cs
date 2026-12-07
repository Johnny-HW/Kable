namespace Kable.Hsms;

using System;
using Kable.Hsms.Codecs;

/// <summary>
/// Configuration options for <see cref="HsmsClient"/> (SEMI E37 HSMS-SS).
/// </summary>
public sealed class HsmsOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5000;
    public ushort SessionId { get; set; }
    public TimeSpan T3ReplyTimeout { get; set; } = TimeSpan.FromSeconds(45);
    public TimeSpan T6ControlTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public int MaxMessageSize { get; set; } = HsmsCodec.DefaultMaxMessageSize;
    public bool AutoSelect { get; set; } = true;
    public bool AutoReplyLinktest { get; set; } = true;
}
