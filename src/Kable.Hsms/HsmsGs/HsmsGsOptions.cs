namespace Kable.Hsms.HsmsGs;

using System;
using System.Collections.Generic;
using Kable.Hsms.Codecs;

/// <summary>
/// Connection role for a SEMI E37.2 HSMS-GS multiplexer.
/// </summary>
public enum HsmsGsRole
{
    Active = 0,
    Passive = 1
}

/// <summary>
/// Configuration options for <see cref="HsmsGsMultiplexer"/> (SEMI E37.2 HSMS-GS).
/// </summary>
public sealed record HsmsGsOptions
{
    public HsmsGsRole Role { get; set; } = HsmsGsRole.Active;
    public TimeSpan T3ReplyTimeout { get; set; } = TimeSpan.FromSeconds(45);
    public TimeSpan T6ControlTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan T7NotSelectedTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan T8NetworkIntercharacterTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan LinktestInterval { get; set; } = TimeSpan.Zero;
    public int MaxMessageSize { get; set; } = HsmsCodec.DefaultMaxMessageSize;
    public bool AutoReplyLinktest { get; set; } = true;
    public bool AutoRejectUnexpected { get; set; } = true;
    public bool AllowDynamicSessions { get; set; } = true;
    public IReadOnlyCollection<ushort>? AllowedSessionIds { get; set; }
    public TimeProvider? TimeProvider { get; set; }

    internal void Validate()
        => ValidateValues(
            T3ReplyTimeout,
            T6ControlTimeout,
            T7NotSelectedTimeout,
            T8NetworkIntercharacterTimeout,
            LinktestInterval,
            MaxMessageSize);

    private static void ValidateValues(
        TimeSpan t3ReplyTimeout,
        TimeSpan t6ControlTimeout,
        TimeSpan t7NotSelectedTimeout,
        TimeSpan t8NetworkIntercharacterTimeout,
        TimeSpan linktestInterval,
        int maxMessageSize)
    {
        ValidateNonNegative(t3ReplyTimeout, nameof(t3ReplyTimeout));
        ValidateNonNegative(t6ControlTimeout, nameof(t6ControlTimeout));
        ValidateNonNegative(t7NotSelectedTimeout, nameof(t7NotSelectedTimeout));
        ValidateNonNegative(t8NetworkIntercharacterTimeout, nameof(t8NetworkIntercharacterTimeout));
        ValidateNonNegative(linktestInterval, nameof(linktestInterval));

        if (maxMessageSize < Protocol.HsmsHeader.HeaderSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxMessageSize),
                $"MaxMessageSize must be at least {Protocol.HsmsHeader.HeaderSize} bytes.");
        }
    }

    private static void ValidateNonNegative(TimeSpan value, string paramName)
    {
        if (value < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, $"{paramName} must be non-negative.");
        }
    }
}

/// <summary>
/// Event arguments describing a logical session state transition in <see cref="HsmsGsMultiplexer"/>.
/// </summary>
public sealed class HsmsGsSessionEventArgs : EventArgs
{
    public HsmsGsSessionHandle Session { get; }
    public ushort SessionId => Session.SessionId;
    public string Reason { get; }

    public HsmsGsSessionEventArgs(HsmsGsSessionHandle session, string reason)
    {
        Session = session;
        Reason = reason;
    }
}
