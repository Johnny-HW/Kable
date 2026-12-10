namespace Kable.Transports;

using System;
using System.Net.Sockets;
#if NETSTANDARD2_0
using System.Runtime.InteropServices;
#endif

/// <summary>
/// Immutable socket and keep-alive options for <see cref="TcpConnectionFactory"/>.
/// </summary>
public sealed record TcpTransportOptions
{
    public bool NoDelay { get; init; } = true;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.Zero;
    public bool EnableKeepAlive { get; init; } = false;
    public TimeSpan KeepAliveTime { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(1);
    public int KeepAliveRetryCount { get; init; } = 3;
    public int? ReceiveBufferSize { get; init; }
    public int? SendBufferSize { get; init; }
    public LingerOption? LingerOption { get; init; }
    public AddressFamily? AddressFamily { get; init; }

    /// <summary>
    /// Returns a copy with TCP keep-alive enabled using industrial fast-fail defaults unless overridden.
    /// </summary>
    public TcpTransportOptions EnableIndustrialKeepAlive(
        TimeSpan? keepAliveTime = null,
        TimeSpan? keepAliveInterval = null,
        int? retryCount = null) =>
        this with
        {
            EnableKeepAlive = true,
            KeepAliveTime = keepAliveTime ?? KeepAliveTime,
            KeepAliveInterval = keepAliveInterval ?? KeepAliveInterval,
            KeepAliveRetryCount = retryCount ?? KeepAliveRetryCount
        };

    /// <summary>
    /// Validates option bounds and returns an isolated defensive copy.
    /// </summary>
    public TcpTransportOptions Snapshot()
    {
        if (ConnectTimeout < TimeSpan.Zero)
        {
            ThrowOutOfRange(nameof(ConnectTimeout), ConnectTimeout, "ConnectTimeout cannot be negative.");
        }

        if (EnableKeepAlive)
        {
            if (KeepAliveTime <= TimeSpan.Zero)
            {
                ThrowOutOfRange(nameof(KeepAliveTime), KeepAliveTime, "KeepAliveTime must be positive when keep-alive is enabled.");
            }

            if (KeepAliveInterval <= TimeSpan.Zero)
            {
                ThrowOutOfRange(nameof(KeepAliveInterval), KeepAliveInterval, "KeepAliveInterval must be positive when keep-alive is enabled.");
            }

            if (KeepAliveRetryCount <= 0)
            {
                ThrowOutOfRange(nameof(KeepAliveRetryCount), KeepAliveRetryCount, "KeepAliveRetryCount must be positive when keep-alive is enabled.");
            }
        }

        if (ReceiveBufferSize is <= 0)
        {
            ThrowOutOfRange(nameof(ReceiveBufferSize), ReceiveBufferSize, "ReceiveBufferSize must be positive.");
        }

        if (SendBufferSize is <= 0)
        {
            ThrowOutOfRange(nameof(SendBufferSize), SendBufferSize, "SendBufferSize must be positive.");
        }

        return this with
        {
            LingerOption = LingerOption is null ? null : new LingerOption(LingerOption.Enabled, LingerOption.LingerTime)
        };
    }

    internal void ApplyTo(Socket socket)
    {
        if (socket is null)
        {
            throw new ArgumentNullException(nameof(socket));
        }

        socket.NoDelay = NoDelay;

        if (ReceiveBufferSize is { } receiveBufferSize)
        {
            socket.ReceiveBufferSize = receiveBufferSize;
        }

        if (SendBufferSize is { } sendBufferSize)
        {
            socket.SendBufferSize = sendBufferSize;
        }

        if (LingerOption is not null)
        {
            socket.LingerState = new LingerOption(LingerOption.Enabled, LingerOption.LingerTime);
        }

        if (!EnableKeepAlive)
        {
            return;
        }

        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);

#if NET8_0_OR_GREATER
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, ToPositiveWholeSeconds(KeepAliveTime));
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, ToPositiveWholeSeconds(KeepAliveInterval));
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, KeepAliveRetryCount);
#elif NETSTANDARD2_0
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            byte[] keepAliveValues = new byte[12];
            WriteUInt32LittleEndian(keepAliveValues, 0, 1u);
            WriteUInt32LittleEndian(keepAliveValues, 4, ToPositiveMillisecondsUInt32(KeepAliveTime));
            WriteUInt32LittleEndian(keepAliveValues, 8, ToPositiveMillisecondsUInt32(KeepAliveInterval));
            socket.IOControl(IOControlCode.KeepAliveValues, keepAliveValues, null);
        }
#endif
    }

    private static void ThrowOutOfRange(string paramName, object? actualValue, string message)
        => throw new ArgumentOutOfRangeException(paramName, actualValue, message);

#if NET8_0_OR_GREATER
    private static int ToPositiveWholeSeconds(TimeSpan duration)
        => Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds));
#endif

#if NETSTANDARD2_0
    private static uint ToPositiveMillisecondsUInt32(TimeSpan duration)
    {
        double ms = Math.Ceiling(duration.TotalMilliseconds);
        if (ms <= 1) return 1u;
        if (ms >= uint.MaxValue) return uint.MaxValue;
        return (uint)ms;
    }

    private static void WriteUInt32LittleEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }
#endif
}
