namespace Kable.Transports;

using System;
using System.IO.Ports;

/// <summary>
/// Immutable configuration options for <see cref="SerialPortConnectionFactory"/> and <see cref="SerialPortConnectionContext"/>.
/// Defaults disable DTR/RTS assertion on open to avoid resetting attached MCUs or RS-485 transceivers.
/// </summary>
public sealed record SerialPortOptions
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
    public TimeSpan ReconnectCooldown { get; init; } = TimeSpan.Zero;
    public bool AbortOnSerialError { get; init; } = false;
    public Action<SerialError>? OnSerialError { get; init; }
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>
    /// Validates serial port settings and returns an isolated defensive copy.
    /// </summary>
    public SerialPortOptions Snapshot()
    {
        if (string.IsNullOrWhiteSpace(PortName))
        {
            throw new ArgumentException("PortName must not be empty.", nameof(PortName));
        }

        if (BaudRate <= 0)
        {
            ThrowOutOfRange(nameof(BaudRate), BaudRate, "BaudRate must be positive.");
        }

        if (DataBits < 5 || DataBits > 8)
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

        if (ReconnectCooldown < TimeSpan.Zero)
        {
            ThrowOutOfRange(nameof(ReconnectCooldown), ReconnectCooldown, "ReconnectCooldown cannot be negative.");
        }

        return this with { };
    }

    private static void ThrowOutOfRange(string paramName, object? actualValue, string message)
        => throw new ArgumentOutOfRangeException(paramName, actualValue, message);
}
