namespace Kable.Hsms;

using System;
using Kable.Core;
using Kable.Hsms.Protocol;

/// <summary>
/// Event arguments raised when <see cref="HsmsServer"/> receives a primary SECS-II message.
/// </summary>
public sealed class HsmsServerMessageEventArgs : EventArgs
{
    public IServerSession<HsmsMessage> Session { get; }
    public HsmsMessage Message { get; }
    public string ConnectionId => Session.ConnectionId;

    public HsmsServerMessageEventArgs(IServerSession<HsmsMessage> session, HsmsMessage message)
    {
        Session = session;
        Message = message;
    }
}

/// <summary>
/// Classifies HSMS protocol errors and timer expirations surfaced via <see cref="HsmsClient.ProtocolError"/> and <see cref="HsmsServer.ProtocolError"/>.
/// </summary>
public enum HsmsProtocolErrorKind
{
    NotSelectedTimeoutT7 = 0,
    IntercharacterTimeoutT8 = 1,
    LinktestTimeout = 2,
    UnexpectedDataWhileNotSelected = 3,
    UnknownSType = 4,
    UnsupportedPType = 5,
    RejectedByPeer = 6
}

/// <summary>
/// Event arguments describing an HSMS protocol violation or timer expiration.
/// </summary>
public sealed class HsmsProtocolErrorEventArgs : EventArgs
{
    public HsmsProtocolErrorKind Kind { get; }
    public string Message { get; }
    public HsmsHeader? OffendingHeader { get; }
    public byte? RejectReason { get; }

    public HsmsProtocolErrorEventArgs(
        HsmsProtocolErrorKind kind,
        string message,
        HsmsHeader? offendingHeader = null,
        byte? rejectReason = null)
    {
        Kind = kind;
        Message = message;
        OffendingHeader = offendingHeader;
        RejectReason = rejectReason;
    }
}
