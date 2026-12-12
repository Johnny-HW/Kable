namespace Kable.Hsms.Secs1;

using System;
using Kable.Exceptions;
using Kable.Localization;

/// <summary>
/// Classifies SEMI E4 SECS-I protocol errors and timer expirations.
/// </summary>
public enum Secs1ProtocolErrorKind
{
    T1InterCharacterTimeout = 0,
    T2ProtocolTimeout = 1,
    T3ReplyTimeout = 2,
    T4InterBlockTimeout = 3,
    RetryLimitExceeded = 4,
    InvalidBlockLength = 5,
    ChecksumMismatch = 6,
    BlockSequenceError = 7,
    PayloadLimitExceeded = 8
}

/// <summary>
/// Exception thrown when a SEMI E4 SECS-I transfer or protocol rule fails.
/// </summary>
public sealed class Secs1Exception : KableException
{
    public Secs1ProtocolErrorKind? ErrorKind { get; }

    public Secs1Exception(string message, Secs1ProtocolErrorKind? errorKind = null)
        : base(KableErrorCode.HardwareFault, message)
    {
        ErrorKind = errorKind;
    }

    public Secs1Exception(string message, Exception innerException, Secs1ProtocolErrorKind? errorKind = null)
        : base(KableErrorCode.HardwareFault, message, innerException)
    {
        ErrorKind = errorKind;
    }
}

/// <summary>
/// Event arguments raised when <see cref="Secs1Session"/> observes a SEMI E4 protocol fault or timer expiration.
/// </summary>
public sealed class Secs1ProtocolErrorEventArgs : EventArgs
{
    public Secs1ProtocolErrorKind Kind { get; }
    public string Message { get; }
    public Secs1BlockHeader? OffendingHeader { get; }

    public Secs1ProtocolErrorEventArgs(
        Secs1ProtocolErrorKind kind,
        string message,
        Secs1BlockHeader? offendingHeader = null)
    {
        Kind = kind;
        Message = message;
        OffendingHeader = offendingHeader;
    }
}
