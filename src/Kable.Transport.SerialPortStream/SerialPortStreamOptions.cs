namespace Kable.Transport.SerialPortStream;

using System;
using System.Threading;
using RJCP.IO.Ports;

/// <summary>
/// Immutable configuration options for <see cref="SerialPortStreamConnectionFactory"/> and
/// <see cref="SerialPortStreamConnectionContext"/>.
/// Defaults disable DTR/RTS assertion on open to avoid resetting attached MCUs or RS-485 transceivers.
/// </summary>
public sealed record SerialPortStreamOptions
{
    public string PortName { get; init; } = "COM1";
    public int BaudRate { get; init; } = 9600;
    public Parity Parity { get; init; } = Parity.None;
    public int DataBits { get; init; } = 8;
    public StopBits StopBits { get; init; } = StopBits.One;
    public bool DtrEnable { get; init; } = false;
    public bool RtsEnable { get; init; } = false;
    public Handshake Handshake { get; init; } = Handshake.None;
    public bool DiscardBuffersOnOpen { get; init; } = true;
    public int? ReadBufferSize { get; init; }
    public int? WriteBufferSize { get; init; }
    public int? ReadTimeout { get; init; }
    public int? WriteTimeout { get; init; }
    public int? XOnLimit { get; init; }
    public int? XOffLimit { get; init; }
    public TimeSpan ReconnectCooldown { get; init; } = TimeSpan.Zero;
    public bool AbortOnSerialError { get; init; } = false;
    public Action<SerialError>? OnSerialError { get; init; }
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>
    /// Validates serial port settings and returns an isolated defensive copy.
    /// </summary>
    public SerialPortStreamOptions Snapshot()
    {
        if (string.IsNullOrWhiteSpace(PortName))
        {
            ThrowArgument(nameof(PortName), "PortName must not be empty.");
        }

        if (BaudRate <= 0)
        {
            ThrowOutOfRange(nameof(BaudRate), BaudRate, "BaudRate must be positive.");
        }

        if (DataBits is < 5 or > 8)
        {
            ThrowOutOfRange(nameof(DataBits), DataBits, "DataBits must be between 5 and 8.");
        }

        if (ReadBufferSize is <= 0)
        {
            ThrowOutOfRange(nameof(ReadBufferSize), ReadBufferSize, "ReadBufferSize must be positive.");
        }

        if (WriteBufferSize is <= 0)
        {
            ThrowOutOfRange(nameof(WriteBufferSize), WriteBufferSize, "WriteBufferSize must be positive.");
        }

        if (ReadTimeout is < Timeout.Infinite)
        {
            ThrowOutOfRange(nameof(ReadTimeout), ReadTimeout, "ReadTimeout cannot be less than Timeout.Infinite (-1).");
        }

        if (WriteTimeout is < Timeout.Infinite)
        {
            ThrowOutOfRange(nameof(WriteTimeout), WriteTimeout, "WriteTimeout cannot be less than Timeout.Infinite (-1).");
        }

        if (XOnLimit is < 0)
        {
            ThrowOutOfRange(nameof(XOnLimit), XOnLimit, "XOnLimit cannot be negative.");
        }

        if (XOffLimit is < 0)
        {
            ThrowOutOfRange(nameof(XOffLimit), XOffLimit, "XOffLimit cannot be negative.");
        }

        if (ReconnectCooldown < TimeSpan.Zero)
        {
            ThrowOutOfRange(nameof(ReconnectCooldown), ReconnectCooldown, "ReconnectCooldown cannot be negative.");
        }

        return this with { };
    }

    private static void ThrowArgument(string paramName, string message)
        => throw new ArgumentException(message, paramName);

    private static void ThrowOutOfRange(string paramName, object? actualValue, string message)
        => throw new ArgumentOutOfRangeException(paramName, actualValue, message);
}
