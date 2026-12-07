namespace Kable.S7.Codecs;

using System;
using System.Buffers;
using System.Buffers.Binary;
using Kable.Codecs;
using Kable.Exceptions;
using Kable.S7.Protocol;

/// <summary>
/// System.IO.Pipelines codec for RFC1006 TPKT (4-byte length prefix) + COTP + S7comm framing.
/// Operates in FIFO mode so COTP CR/CC handshake frames (which carry no S7 PDU Reference) and
/// S7comm Job/AckData frames share one ordered pipeline on <see cref="Kable.Engine.KableSession{TMessage}"/>.
/// </summary>
public sealed class S7Codec : IProtocolCodec<S7Frame>
{
    public const int MinimumFrameSize = S7ProtocolConstants.TpktHeaderSize + 2;
    public const int DefaultMaxFrameSize = 8192;

    public bool SupportsCorrelationId => false;
    public int MaxFrameSize { get; }

    public S7Codec(int maxFrameSize = DefaultMaxFrameSize)
    {
        if (maxFrameSize is < MinimumFrameSize or > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxFrameSize),
                $"MaxFrameSize must be between {MinimumFrameSize} and {ushort.MaxValue} bytes.");
        }

        MaxFrameSize = maxFrameSize;
    }

    public void Encode(S7Frame message, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(output);

        int cotpHeaderLen = 1 + message.CotpBody.Length;
        if (cotpHeaderLen > 254)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"COTP header length ({cotpHeaderLen}) exceeds 254 bytes.");
        }

        int totalLength = S7ProtocolConstants.TpktHeaderSize + 1 + cotpHeaderLen + message.S7Pdu.Length;
        if (totalLength > MaxFrameSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"S7 TPKT frame length ({totalLength} bytes) exceeds MaxFrameSize ({MaxFrameSize} bytes).");
        }

        Span<byte> span = output.GetSpan(totalLength);
        span[0] = S7ProtocolConstants.TpktVersion;
        span[1] = S7ProtocolConstants.TpktReserved;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(2, 2), (ushort)totalLength);
        span[4] = (byte)cotpHeaderLen;
        span[5] = message.CotpPduType;

        int offset = 6;
        if (!message.CotpBody.IsEmpty)
        {
            message.CotpBody.Span.CopyTo(span.Slice(offset, message.CotpBody.Length));
            offset += message.CotpBody.Length;
        }

        if (!message.S7Pdu.IsEmpty)
        {
            message.S7Pdu.Span.CopyTo(span.Slice(offset, message.S7Pdu.Length));
        }

        output.Advance(totalLength);
    }

    public bool TryDecode(ref ReadOnlySequence<byte> buffer, out S7Frame message)
    {
        if (buffer.Length < S7ProtocolConstants.TpktHeaderSize)
        {
            message = null!;
            return false;
        }

        Span<byte> tpkt = stackalloc byte[S7ProtocolConstants.TpktHeaderSize];
        buffer.Slice(0, S7ProtocolConstants.TpktHeaderSize).CopyTo(tpkt);

        if (tpkt[0] != S7ProtocolConstants.TpktVersion || tpkt[1] != S7ProtocolConstants.TpktReserved)
        {
            throw new ProtocolViolationException(
                $"Invalid RFC1006 TPKT header: version=0x{tpkt[0]:X2}, reserved=0x{tpkt[1]:X2}.");
        }

        ushort totalLength = BinaryPrimitives.ReadUInt16BigEndian(tpkt.Slice(2, 2));
        if (totalLength < MinimumFrameSize || totalLength > MaxFrameSize)
        {
            throw new ProtocolViolationException(
                $"RFC1006 TPKT frame length ({totalLength} bytes) is outside [{MinimumFrameSize}, {MaxFrameSize}].");
        }

        if (buffer.Length < totalLength)
        {
            message = null!;
            return false;
        }

        byte[] payload = buffer.Slice(S7ProtocolConstants.TpktHeaderSize, totalLength - S7ProtocolConstants.TpktHeaderSize).ToArray();
        byte cotpLengthIndicator = payload[0];
        int cotpHeaderTotal = 1 + cotpLengthIndicator;
        if (cotpLengthIndicator < 1 || cotpHeaderTotal > payload.Length)
        {
            throw new ProtocolViolationException(
                $"Invalid COTP length indicator ({cotpLengthIndicator}) for payload length ({payload.Length}).");
        }

        byte cotpPduType = payload[1];
        ReadOnlyMemory<byte> cotpBody = cotpLengthIndicator > 1
            ? payload.AsMemory(2, cotpLengthIndicator - 1)
            : ReadOnlyMemory<byte>.Empty;
        ReadOnlyMemory<byte> s7Pdu = cotpHeaderTotal < payload.Length
            ? payload.AsMemory(cotpHeaderTotal)
            : ReadOnlyMemory<byte>.Empty;

        message = new S7Frame(cotpPduType, cotpBody, s7Pdu);
        buffer = buffer.Slice(buffer.GetPosition(totalLength));
        return true;
    }

    public string? ExtractCorrelationId(S7Frame message) => null;

    public bool IsAutonomousMessage(S7Frame message) => false;
}
