namespace Kable.EtherNetIp.Codecs;

using System;
using System.Buffers;
using System.Globalization;
using Kable.Codecs;
using Kable.EtherNetIp.Protocol;
using Kable.Exceptions;

/// <summary>
/// System.IO.Pipelines codec for ODVA EtherNet/IP 24-byte Encapsulation framing.
/// Uses the 8-byte SenderContext field as a full-duplex correlation identifier.
/// </summary>
public sealed class EtherNetIpCodec : INumericCorrelationCodec<EipFrame>
{
    public const int DefaultMaxFrameSize = EipEncapsulationHeader.HeaderSize + ushort.MaxValue;

    public bool SupportsCorrelationId => true;
    public int MaxFrameSize { get; }

    public EtherNetIpCodec(int maxFrameSize = DefaultMaxFrameSize)
    {
        if (maxFrameSize < EipEncapsulationHeader.HeaderSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxFrameSize),
                $"MaxFrameSize must be at least {EipEncapsulationHeader.HeaderSize} bytes.");
        }

        MaxFrameSize = maxFrameSize;
    }

    public void Encode(EipFrame message, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(output);

        int payloadLength = message.Payload.Length;
        int totalLength = EipEncapsulationHeader.HeaderSize + payloadLength;
        if (payloadLength > ushort.MaxValue || totalLength > MaxFrameSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"EtherNet/IP frame length ({totalLength} bytes) exceeds limit (maxFrameSize={MaxFrameSize}, maxPayload={ushort.MaxValue}).");
        }

        var normalizedHeader = message.Header.Length == payloadLength
            ? message.Header
            : message.Header with { Length = (ushort)payloadLength };

        var span = output.GetSpan(totalLength);
        normalizedHeader.WriteTo(span.Slice(0, EipEncapsulationHeader.HeaderSize));

        if (payloadLength > 0)
        {
            message.Payload.Span.CopyTo(span.Slice(EipEncapsulationHeader.HeaderSize, payloadLength));
        }

        output.Advance(totalLength);
    }

    public bool TryDecode(ref ReadOnlySequence<byte> buffer, out EipFrame message)
    {
        if (buffer.Length < EipEncapsulationHeader.HeaderSize)
        {
            message = null!;
            return false;
        }

        Span<byte> headerBytes = stackalloc byte[EipEncapsulationHeader.HeaderSize];
        buffer.Slice(0, EipEncapsulationHeader.HeaderSize).CopyTo(headerBytes);

        var header = EipEncapsulationHeader.ReadFrom(headerBytes);
        int totalFrameSize = EipEncapsulationHeader.HeaderSize + header.Length;

        if (totalFrameSize > MaxFrameSize)
        {
            throw new ProtocolViolationException(
                $"EtherNet/IP frame length ({totalFrameSize} bytes) exceeds MaxFrameSize ({MaxFrameSize} bytes).");
        }

        if (buffer.Length < totalFrameSize)
        {
            message = null!;
            return false;
        }

        ReadOnlyMemory<byte> payload = header.Length == 0
            ? ReadOnlyMemory<byte>.Empty
            : buffer.Slice(EipEncapsulationHeader.HeaderSize, header.Length).ToArray();

        message = new EipFrame(header, payload);
        buffer = buffer.Slice(buffer.GetPosition(totalFrameSize));
        return true;
    }

    public bool TryExtractCorrelationKey(EipFrame message, out ulong key)
    {
        ArgumentNullException.ThrowIfNull(message);
        key = message.Header.SenderContext;
        return true;
    }

    public string? ExtractCorrelationId(EipFrame message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Header.SenderContext.ToString("X16", CultureInfo.InvariantCulture);
    }

    public bool IsAutonomousMessage(EipFrame message) => false;
}
