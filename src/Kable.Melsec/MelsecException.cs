namespace Kable.Melsec;

using System;
using Kable.Exceptions;
using Kable.Localization;

/// <summary>
/// Exception thrown when a Mitsubishi SLMP / MC Protocol 3E operation fails with a PLC EndCode or protocol error.
/// </summary>
public sealed class MelsecException : KableException
{
    public ushort? EndCode { get; }

    public MelsecException(string message, ushort? endCode = null)
        : base(KableErrorCode.HardwareFault, message)
    {
        EndCode = endCode;
    }

    public MelsecException(string message, Exception innerException, ushort? endCode = null)
        : base(KableErrorCode.HardwareFault, message, innerException)
    {
        EndCode = endCode;
    }
}
