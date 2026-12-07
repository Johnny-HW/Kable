namespace Kable.Hsms;

using System;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Kable.Localization;

/// <summary>
/// Exception thrown when a SEMI E37 HSMS control handshake or protocol error occurs.
/// </summary>
public sealed class HsmsException : KableException
{
    public HsmsSType? SType { get; }
    public byte? SelectStatus { get; }
    public byte? RejectReason { get; }

    public HsmsException(
        string message,
        HsmsSType? sType = null,
        byte? selectStatus = null,
        byte? rejectReason = null)
        : base(KableErrorCode.HardwareFault, message)
    {
        SType = sType;
        SelectStatus = selectStatus;
        RejectReason = rejectReason;
    }

    public HsmsException(
        string message,
        Exception innerException,
        HsmsSType? sType = null,
        byte? selectStatus = null,
        byte? rejectReason = null)
        : base(KableErrorCode.HardwareFault, message, innerException)
    {
        SType = sType;
        SelectStatus = selectStatus;
        RejectReason = rejectReason;
    }
}
