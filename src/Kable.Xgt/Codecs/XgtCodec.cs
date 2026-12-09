namespace Kable.Xgt.Codecs;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using Kable.Codecs;
using Kable.Exceptions;
using Kable.Xgt.Protocol;

/// <summary>
/// System.IO.Pipelines codec for LS ELECTRIC XGT FEnet 20-byte framing.
/// Uses the 2-byte InvokeId field as a full-duplex correlation identifier.
/// </summary>
public sealed class XgtCodec : INumericCorrelationCodec<XgtFrame>
{
    public const int DefaultMaxFrameSize = XgtProtocolConstants.HeaderSize + ushort.MaxValue;

    public bool SupportsCorrelationId => true;
    public int MaxFrameSize { get; }

    public XgtCodec(int maxFrameSize = DefaultMaxFrameSize)
    {
        if (maxFrameSize < XgtProtocolConstants.HeaderSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxFrameSize),
                $"MaxFrameSize must be at least {XgtProtocolConstants.HeaderSize} bytes.");
        }

        MaxFrameSize = maxFrameSize;
    }

    public void Encode(XgtFrame message, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(output);

        int payloadLength = message.Payload.Length;
        int totalLength = XgtProtocolConstants.HeaderSize + payloadLength;
        if (payloadLength > ushort.MaxValue || totalLength > MaxFrameSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"XGT frame length ({totalLength} bytes) exceeds limit (maxFrameSize={MaxFrameSize}, maxPayload={ushort.MaxValue}).");
        }

        var normalizedHeader = message.Header.Length == payloadLength
            ? message.Header
            : message.Header with { Length = (ushort)payloadLength };

        Span<byte> span = output.GetSpan(totalLength);
        normalizedHeader.WriteTo(span[..XgtProtocolConstants.HeaderSize]);

        if (payloadLength > 0)
        {
            message.Payload.Span.CopyTo(span.Slice(XgtProtocolConstants.HeaderSize, payloadLength));
        }

        output.Advance(totalLength);
    }

    public bool TryDecode(ref ReadOnlySequence<byte> buffer, out XgtFrame message)
    {
        if (buffer.Length < XgtProtocolConstants.HeaderSize)
        {
            message = null!;
            return false;
        }

        Span<byte> headerBytes = stackalloc byte[XgtProtocolConstants.HeaderSize];
        buffer.Slice(0, XgtProtocolConstants.HeaderSize).CopyTo(headerBytes);

        var header = XgtHeader.ReadFrom(headerBytes);
        int totalFrameSize = XgtProtocolConstants.HeaderSize + header.Length;

        if (totalFrameSize > MaxFrameSize)
        {
            throw new ProtocolViolationException(
                $"XGT frame length ({totalFrameSize} bytes) exceeds MaxFrameSize ({MaxFrameSize} bytes).");
        }

        if (buffer.Length < totalFrameSize)
        {
            message = null!;
            return false;
        }

        ReadOnlyMemory<byte> payload = header.Length == 0
            ? ReadOnlyMemory<byte>.Empty
            : buffer.Slice(XgtProtocolConstants.HeaderSize, header.Length).ToArray();

        message = new XgtFrame(header, payload);
        buffer = buffer.Slice(buffer.GetPosition(totalFrameSize));
        return true;
    }

    public bool TryExtractCorrelationKey(XgtFrame message, out ulong key)
    {
        ArgumentNullException.ThrowIfNull(message);
        key = message.InvokeId;
        return true;
    }

    public string? ExtractCorrelationId(XgtFrame message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.InvokeId.ToString("X4", CultureInfo.InvariantCulture);
    }

    public bool IsAutonomousMessage(XgtFrame message) => false;
}
