namespace Kable.Core.Plc;

using System;
using System.Diagnostics.CodeAnalysis;

/// <summary>Non-throwing result wrapper for PLC tag read and write operations.</summary>
[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "Factory methods requested by PlcReadResult<T> contract.")]
public readonly record struct PlcReadResult<T>(
    bool IsSuccess,
    T Value,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    Exception? Exception = null)
{
    public static PlcReadResult<T> Ok(T value) => new(true, value);

    public static PlcReadResult<T> Fail(string errorCode, string errorMessage, Exception? exception = null) =>
        new(false, default!, errorCode, errorMessage, exception);
}
