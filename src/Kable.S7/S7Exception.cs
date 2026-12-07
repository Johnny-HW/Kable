namespace Kable.S7;

using System;
using Kable.Exceptions;
using Kable.Localization;
using Kable.S7.Protocol;

/// <summary>
/// Exception thrown when a COTP handshake or S7comm PDU operation fails with a protocol or PLC error.
/// </summary>
public sealed class S7Exception : KableException
{
    public byte ErrorClass { get; }
    public byte S7ErrorCode { get; }
    public S7ReturnCode ReturnCode { get; }

    public S7Exception(
        string message,
        byte errorClass = 0,
        byte s7ErrorCode = 0,
        S7ReturnCode returnCode = S7ReturnCode.Reserved)
        : base(KableErrorCode.HardwareFault, message)
    {
        ErrorClass = errorClass;
        S7ErrorCode = s7ErrorCode;
        ReturnCode = returnCode;
    }

    public S7Exception(
        string message,
        Exception innerException,
        byte errorClass = 0,
        byte s7ErrorCode = 0,
        S7ReturnCode returnCode = S7ReturnCode.Reserved)
        : base(KableErrorCode.HardwareFault, message, innerException)
    {
        ErrorClass = errorClass;
        S7ErrorCode = s7ErrorCode;
        ReturnCode = returnCode;
    }
}
