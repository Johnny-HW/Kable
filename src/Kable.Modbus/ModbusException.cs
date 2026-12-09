namespace Kable.Modbus;

using System;
using Kable.Exceptions;
using Kable.Localization;

/// <summary>
/// Exception thrown when a Modbus master operation receives a Modbus exception response or invalid protocol response.
/// </summary>
public sealed class ModbusException : KableException
{
    public byte? ExceptionCode { get; }

    public ModbusException(string message, byte? exceptionCode = null)
        : base(KableErrorCode.HardwareFault, message)
    {
        ExceptionCode = exceptionCode;
    }

    public ModbusException(string message, Exception innerException, byte? exceptionCode = null)
        : base(KableErrorCode.HardwareFault, message, innerException)
    {
        ExceptionCode = exceptionCode;
    }
}
