namespace Kable.Hsms.Codecs;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using Kable.Codecs;
using Kable.Exceptions;
using Kable.Hsms.Protocol;

/// <summary>
/// System.IO.Pipelines codec for SEMI E37 HSMS 4-byte length-prefixed framing.
/// Uses the 4-byte SystemBytes field as a full-duplex correlation identifier and enforces T8 intercharacter timeout.
/// </summary>
public sealed class HsmsCodec : INumericCorrelationCodec<HsmsMessage>
{
    public const int LengthPrefixSize = 4;
    public const int DefaultMaxMessageSize = 16 * 1024 * 1024;
    public static readonly TimeSpan DefaultT8Timeout = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _t8Timeout;
    private readonly TimeProvider _timeProvider;
    private bool _inPartialFrame;
    private long _lastPartialLength;
    private long _lastProgressTimestamp;

    public bool SupportsCorrelationId => true;
    public int MaxMessageSize { get; }
    public TimeSpan T8NetworkIntercharacterTimeout => _t8Timeout;

    public HsmsCodec(
        int maxMessageSize = DefaultMaxMessageSize,
        TimeSpan? t8NetworkIntercharacterTimeout = null,
        TimeProvider? timeProvider = null)
    {
        if (maxMessageSize < HsmsHeader.HeaderSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxMessageSize),
                $"MaxMessageSize must be at least {HsmsHeader.HeaderSize} bytes.");
        }

        _t8Timeout = t8NetworkIntercharacterTimeout ?? DefaultT8Timeout;
        if (_t8Timeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(t8NetworkIntercharacterTimeout),
                "T8 network intercharacter timeout must be non-negative.");
        }

        MaxMessageSize = maxMessageSize;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Encodes an <see cref="HsmsMessage"/> into a standalone 4-byte length-prefixed HSMS frame buffer.</summary>
    public static byte[] EncodeFrame(HsmsMessage message, int maxMessageSize = DefaultMaxMessageSize)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (maxMessageSize < HsmsHeader.HeaderSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxMessageSize),
                $"MaxMessageSize must be at least {HsmsHeader.HeaderSize} bytes.");
        }

        int messageLength = HsmsHeader.HeaderSize + message.Body.Length;
        if (messageLength > maxMessageSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"HSMS message length ({messageLength} bytes) exceeds MaxMessageSize ({maxMessageSize} bytes).");
        }

        byte[] frame = new byte[LengthPrefixSize + messageLength];
        WriteFrameHeader(frame, messageLength, message.Header);
        if (!message.Body.IsEmpty)
        {
            message.Body.Span.CopyTo(frame.AsSpan(LengthPrefixSize + HsmsHeader.HeaderSize));
        }

        return frame;
    }

    /// <summary>Decodes a standalone 4-byte length-prefixed HSMS frame buffer into an <see cref="HsmsMessage"/>.</summary>
    public static HsmsMessage DecodeFrame(ReadOnlySpan<byte> frame, int maxMessageSize = DefaultMaxMessageSize)
    {
        if (maxMessageSize < HsmsHeader.HeaderSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxMessageSize),
                $"MaxMessageSize must be at least {HsmsHeader.HeaderSize} bytes.");
        }

        if (frame.Length < LengthPrefixSize + HsmsHeader.HeaderSize)
        {
            throw new ProtocolViolationException(
                $"HSMS frame length ({frame.Length} bytes) is shorter than minimum {LengthPrefixSize + HsmsHeader.HeaderSize} bytes.");
        }

        uint messageLength = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(0, LengthPrefixSize));
        if (messageLength < HsmsHeader.HeaderSize || messageLength > (uint)maxMessageSize)
        {
            throw new ProtocolViolationException(
                $"HSMS message length ({messageLength} bytes) is outside valid range [{HsmsHeader.HeaderSize}, {maxMessageSize}].");
        }

        long totalFrameLength = LengthPrefixSize + (long)messageLength;
        if (frame.Length < totalFrameLength)
        {
            throw new ProtocolViolationException(
                $"Truncated HSMS frame: expected {totalFrameLength} bytes, got {frame.Length} bytes.");
        }

        var header = HsmsHeader.ReadFrom(frame.Slice(LengthPrefixSize, HsmsHeader.HeaderSize));
        int bodyLength = (int)messageLength - HsmsHeader.HeaderSize;
        ReadOnlyMemory<byte> body = bodyLength == 0
            ? ReadOnlyMemory<byte>.Empty
            : frame.Slice(LengthPrefixSize + HsmsHeader.HeaderSize, bodyLength).ToArray();
        return new HsmsMessage(header, body);
    }

    /// <summary>Returns a copy of a length-prefixed HSMS frame with its 4-byte header SystemBytes field replaced.</summary>
    public static byte[] WithSystemBytes(ReadOnlySpan<byte> frame, uint systemBytes)
    {
        if (frame.Length < LengthPrefixSize + HsmsHeader.HeaderSize)
        {
            throw new ArgumentException(
                $"HSMS frame must be at least {LengthPrefixSize + HsmsHeader.HeaderSize} bytes.",
                nameof(frame));
        }

        byte[] copy = frame.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(LengthPrefixSize + 6, 4), systemBytes);
        return copy;
    }

    public void Encode(HsmsMessage message, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(output);

        int messageLength = HsmsHeader.HeaderSize + message.Body.Length;
        if (messageLength > MaxMessageSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"HSMS message length ({messageLength} bytes) exceeds MaxMessageSize ({MaxMessageSize} bytes).");
        }

        var headerSpan = output.GetSpan(LengthPrefixSize + HsmsHeader.HeaderSize);
        WriteFrameHeader(headerSpan, messageLength, message.Header);
        output.Advance(LengthPrefixSize + HsmsHeader.HeaderSize);

        if (!message.Body.IsEmpty)
        {
            output.Write(message.Body.Span);
        }
    }

    private static void WriteFrameHeader(Span<byte> destination, int messageLength, HsmsHeader header)
    {
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(0, LengthPrefixSize), (uint)messageLength);
        header.WriteTo(destination.Slice(LengthPrefixSize, HsmsHeader.HeaderSize));
    }

    public bool TryDecode(ref ReadOnlySequence<byte> buffer, out HsmsMessage message)
    {
        if (buffer.IsEmpty)
        {
            ResetPartialFrame();
            message = null!;
            return false;
        }

        CheckT8IntercharacterTimeout();

        if (buffer.Length < LengthPrefixSize)
        {
            TrackPartialProgress(buffer.Length);
            message = null!;
            return false;
        }

        Span<byte> lenBytes = stackalloc byte[LengthPrefixSize];
        buffer.Slice(0, LengthPrefixSize).CopyTo(lenBytes);
        uint messageLength = BinaryPrimitives.ReadUInt32BigEndian(lenBytes);

        if (messageLength < HsmsHeader.HeaderSize || messageLength > (uint)MaxMessageSize)
        {
            ResetPartialFrame();
            throw new ProtocolViolationException(
                $"HSMS message length ({messageLength} bytes) is outside valid range [{HsmsHeader.HeaderSize}, {MaxMessageSize}].");
        }

        long totalFrameLength = LengthPrefixSize + (long)messageLength;
        if (buffer.Length < totalFrameLength)
        {
            TrackPartialProgress(buffer.Length);
            message = null!;
            return false;
        }

        Span<byte> headerBytes = stackalloc byte[HsmsHeader.HeaderSize];
        buffer.Slice(LengthPrefixSize, HsmsHeader.HeaderSize).CopyTo(headerBytes);
        var header = HsmsHeader.ReadFrom(headerBytes);

        int bodyLength = (int)messageLength - HsmsHeader.HeaderSize;
        ReadOnlyMemory<byte> body = bodyLength == 0
            ? ReadOnlyMemory<byte>.Empty
            : buffer.Slice(LengthPrefixSize + HsmsHeader.HeaderSize, bodyLength).ToArray();

        message = new HsmsMessage(header, body);
        buffer = buffer.Slice(buffer.GetPosition(totalFrameLength));
        ResetPartialFrame();
        return true;
    }

    public bool TryExtractCorrelationKey(HsmsMessage message, out ulong key)
    {
        ArgumentNullException.ThrowIfNull(message);
        key = message.Header.SystemBytes;
        return true;
    }

    public string? ExtractCorrelationId(HsmsMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Header.SystemBytes.ToString("X8", CultureInfo.InvariantCulture);
    }

    public bool IsAutonomousMessage(HsmsMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var header = message.Header;

        if (header.PType != HsmsHeader.Secs2PType || !Enum.IsDefined(header.SType))
        {
            return true;
        }

        if (header.SType == HsmsSType.DataMessage)
        {
            return (header.Function & 1) == 1 && header.Function != 0;
        }

        return header.SType is HsmsSType.SelectReq
            or HsmsSType.DeselectReq
            or HsmsSType.LinktestReq
            or HsmsSType.SeparateReq;
    }

    private void CheckT8IntercharacterTimeout()
    {
        if (!_inPartialFrame || _t8Timeout <= TimeSpan.Zero)
        {
            return;
        }

        var elapsed = _timeProvider.GetElapsedTime(_lastProgressTimestamp);
        if (elapsed >= _t8Timeout)
        {
            ResetPartialFrame();
            throw new ProtocolViolationException(
                $"HSMS T8 network intercharacter timeout ({_t8Timeout.TotalMilliseconds:F0} ms) exceeded.");
        }
    }

    private void TrackPartialProgress(long currentLength)
    {
        if (!_inPartialFrame || currentLength != _lastPartialLength)
        {
            _inPartialFrame = true;
            _lastPartialLength = currentLength;
            _lastProgressTimestamp = _timeProvider.GetTimestamp();
        }
    }

    private void ResetPartialFrame()
    {
        _inPartialFrame = false;
        _lastPartialLength = 0;
        _lastProgressTimestamp = 0;
    }
}
