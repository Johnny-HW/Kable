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
/// Uses the 4-byte SystemBytes field as a full-duplex correlation identifier.
/// </summary>
public sealed class HsmsCodec : INumericCorrelationCodec<HsmsMessage>
{
    public const int LengthPrefixSize = 4;
    public const int DefaultMaxMessageSize = 16 * 1024 * 1024;

    public bool SupportsCorrelationId => true;
    public int MaxMessageSize { get; }

    public HsmsCodec(int maxMessageSize = DefaultMaxMessageSize)
    {
        if (maxMessageSize < HsmsHeader.HeaderSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxMessageSize),
                $"MaxMessageSize must be at least {HsmsHeader.HeaderSize} bytes.");
        }

        MaxMessageSize = maxMessageSize;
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
        BinaryPrimitives.WriteUInt32BigEndian(headerSpan.Slice(0, LengthPrefixSize), (uint)messageLength);
        message.Header.WriteTo(headerSpan.Slice(LengthPrefixSize, HsmsHeader.HeaderSize));
        output.Advance(LengthPrefixSize + HsmsHeader.HeaderSize);

        if (!message.Body.IsEmpty)
        {
            output.Write(message.Body.Span);
        }
    }

    public bool TryDecode(ref ReadOnlySequence<byte> buffer, out HsmsMessage message)
    {
        if (buffer.Length < LengthPrefixSize)
        {
            message = null!;
            return false;
        }

        Span<byte> lenBytes = stackalloc byte[LengthPrefixSize];
        buffer.Slice(0, LengthPrefixSize).CopyTo(lenBytes);
        uint messageLength = BinaryPrimitives.ReadUInt32BigEndian(lenBytes);

        if (messageLength < HsmsHeader.HeaderSize || messageLength > (uint)MaxMessageSize)
        {
            throw new ProtocolViolationException(
                $"HSMS message length ({messageLength} bytes) is outside valid range [{HsmsHeader.HeaderSize}, {MaxMessageSize}].");
        }

        long totalFrameLength = LengthPrefixSize + (long)messageLength;
        if (buffer.Length < totalFrameLength)
        {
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

        if (header.SType == HsmsSType.DataMessage)
        {
            return (header.Function & 1) == 1 && header.Function != 0;
        }

        return header.SType is HsmsSType.SelectReq
            or HsmsSType.DeselectReq
            or HsmsSType.LinktestReq
            or HsmsSType.SeparateReq;
    }
}
