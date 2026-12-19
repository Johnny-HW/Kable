namespace Kable.Hsms;

using System;
using Kable.Hsms.Codecs;

/// <summary>
/// Configuration options for <see cref="HsmsClient"/> and <see cref="HsmsServer"/> (SEMI E37 HSMS-SS).
/// </summary>
public sealed class HsmsOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5000;
    public ushort SessionId { get; set; }
    public TimeSpan T3ReplyTimeout { get; set; } = TimeSpan.FromSeconds(45);
    public TimeSpan T5ConnectSeparation { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan T6ControlTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan T7NotSelectedTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan T8NetworkIntercharacterTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan LinktestInterval { get; set; } = TimeSpan.Zero;
    public int MaxMessageSize { get; set; } = HsmsCodec.DefaultMaxMessageSize;
    public bool AutoSelect { get; set; } = true;
    public bool AutoReplyLinktest { get; set; } = true;
    public bool AutoRejectUnexpected { get; set; } = true;
    /// <summary>When <see langword="true"/>, rejects additional <c>Select.req</c> connections with status 1 while a session is already selected.</summary>
    public bool SingleSelectedSession { get; set; }
    public TimeProvider? TimeProvider { get; set; }
}
