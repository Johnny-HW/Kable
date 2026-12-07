namespace Kable.Xgt;

using System;
using Kable.Exceptions;
using Kable.Localization;

/// <summary>
/// Exception thrown when an LS ELECTRIC XGT FEnet protocol or PLC error status is returned.
/// </summary>
public sealed class XgtException : KableException
{
    public ushort ErrorStatus { get; }
    public new ushort ErrorCode { get; }

    public XgtException(string message, ushort errorStatus = 0, ushort errorCode = 0)
        : base(KableErrorCode.HardwareFault, message)
    {
        ErrorStatus = errorStatus;
        ErrorCode = errorCode;
    }

    public XgtException(string message, Exception innerException, ushort errorStatus = 0, ushort errorCode = 0)
        : base(KableErrorCode.HardwareFault, message, innerException)
    {
        ErrorStatus = errorStatus;
        ErrorCode = errorCode;
    }
}
