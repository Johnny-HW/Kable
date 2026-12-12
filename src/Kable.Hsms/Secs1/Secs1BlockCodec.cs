namespace Kable.Hsms.Secs1;

using System;
using System.Buffers;
using System.Buffers.Binary;
using Kable.Hsms.Protocol;

/// <summary>
/// Result of decoding a raw SECS-I wire block frame (Length + Header + Payload + Checksum).
/// </summary>
public enum Secs1BlockDecodeStatus
{
    Decoded = 0,
    Incomplete = 1,
    InvalidLength = 2,
    ChecksumMismatch = 3
}

/// <summary>
/// Represents a single segmented SEMI E4 SECS-I block (10-byte header + up to 244-byte payload).
/// </summary>
public readonly record struct Secs1Block(Secs1BlockHeader Header, ReadOnlyMemory<byte> Payload);

/// <summary>
/// SEMI E4 SECS-I block framing, 16-bit unsigned byte-sum checksum, and multi-block segmentation codec.
/// </summary>
public static class Secs1BlockCodec
{
    public const byte Enq = 0x05;
    public const byte Eot = 0x04;
    public const byte Ack = 0x06;
    public const byte Nak = 0x15;

    public const int MinBlockLength = Secs1BlockHeader.HeaderSize;
    public const int MaxBlockLength = 254;
    public const int MaxPayloadPerBlock = MaxBlockLength - MinBlockLength;
    public const int ChecksumSize = 2;

    /// <summary>Computes the 16-bit unsigned byte-sum checksum over <paramref name="headerAndPayload"/>.</summary>
    public static ushort ComputeChecksum(ReadOnlySpan<byte> headerAndPayload)
    {
        uint sum = 0;
        for (int i = 0; i < headerAndPayload.Length; i++)
        {
            sum += headerAndPayload[i];
        }

        return unchecked((ushort)sum);
    }

    /// <summary>Encodes a single SECS-I wire block (Length + Header + Payload + 16-bit Checksum) into <paramref name="output"/>.</summary>
    public static void EncodeBlock(Secs1BlockHeader header, ReadOnlySpan<byte> payload, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (payload.Length > MaxPayloadPerBlock)
        {
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                $"SECS-I block payload ({payload.Length} bytes) exceeds maximum ({MaxPayloadPerBlock} bytes).");
        }

        int blockLength = MinBlockLength + payload.Length;
        int totalBytes = 1 + blockLength + ChecksumSize;
        Span<byte> span = output.GetSpan(totalBytes);
        WriteBlockToSpan(header, payload, span, blockLength);
        output.Advance(totalBytes);
    }

    /// <summary>Encodes a single SECS-I wire block into a newly allocated byte array.</summary>
    public static byte[] EncodeBlockToArray(Secs1BlockHeader header, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPayloadPerBlock)
        {
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                $"SECS-I block payload ({payload.Length} bytes) exceeds maximum ({MaxPayloadPerBlock} bytes).");
        }

        int blockLength = MinBlockLength + payload.Length;
        byte[] buffer = new byte[1 + blockLength + ChecksumSize];
        WriteBlockToSpan(header, payload, buffer, blockLength);
        return buffer;
    }

    /// <summary>
    /// Attempts to decode a complete SECS-I block frame from <paramref name="frameBytes"/> (starting with the Length byte).
    /// </summary>
    public static Secs1BlockDecodeStatus TryDecodeBlock(
        ReadOnlySpan<byte> frameBytes,
        out Secs1BlockHeader header,
        out ReadOnlyMemory<byte> payload,
        out int bytesConsumed)
    {
        header = default;
        payload = ReadOnlyMemory<byte>.Empty;
        bytesConsumed = 0;

        if (frameBytes.IsEmpty)
        {
            return Secs1BlockDecodeStatus.Incomplete;
        }

        byte blockLength = frameBytes[0];
        if (blockLength < MinBlockLength || blockLength > MaxBlockLength)
        {
            bytesConsumed = 1;
            return Secs1BlockDecodeStatus.InvalidLength;
        }

        int totalBytes = 1 + blockLength + ChecksumSize;
        if (frameBytes.Length < totalBytes)
        {
            return Secs1BlockDecodeStatus.Incomplete;
        }

        bytesConsumed = totalBytes;
        ReadOnlySpan<byte> body = frameBytes.Slice(1, blockLength);
        ushort expectedChecksum = ComputeChecksum(body);
        ushort actualChecksum = BinaryPrimitives.ReadUInt16BigEndian(frameBytes.Slice(1 + blockLength, ChecksumSize));
        if (expectedChecksum != actualChecksum)
        {
            return Secs1BlockDecodeStatus.ChecksumMismatch;
        }

        header = Secs1BlockHeader.ReadFrom(body.Slice(0, Secs1BlockHeader.HeaderSize));
        int payloadLength = blockLength - Secs1BlockHeader.HeaderSize;
        payload = payloadLength == 0
            ? ReadOnlyMemory<byte>.Empty
            : body.Slice(Secs1BlockHeader.HeaderSize, payloadLength).ToArray();
        return Secs1BlockDecodeStatus.Decoded;
    }

    /// <summary>Segments an <see cref="HsmsMessage"/> into 1 or more SECS-I blocks (max 244 bytes each).</summary>
    public static Secs1Block[] SegmentMessage(HsmsMessage message, bool rBit)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Header.SType != HsmsSType.DataMessage)
        {
            throw new ArgumentException("Only HSMS DataMessage instances can be segmented into SECS-I blocks.", nameof(message));
        }

        if (message.Body.IsEmpty)
        {
            var singleHeader = Secs1BlockHeader.FromHsmsHeader(message.Header, rBit, eBit: true, blockNumber: 1);
            return [new Secs1Block(singleHeader, ReadOnlyMemory<byte>.Empty)];
        }

        int totalBlocks = (message.Body.Length + MaxPayloadPerBlock - 1) / MaxPayloadPerBlock;
        if (totalBlocks > Secs1BlockHeader.MaxBlockNumber)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"Message requires {totalBlocks} blocks, exceeding SECS-I maximum ({Secs1BlockHeader.MaxBlockNumber}).");
        }

        var blocks = new Secs1Block[totalBlocks];
        int offset = 0;
        for (int i = 0; i < totalBlocks; i++)
        {
            int count = Math.Min(MaxPayloadPerBlock, message.Body.Length - offset);
            bool isLast = i == totalBlocks - 1;
            var blockHeader = Secs1BlockHeader.FromHsmsHeader(
                message.Header,
                rBit,
                eBit: isLast,
                blockNumber: (ushort)(i + 1));
            blocks[i] = new Secs1Block(blockHeader, message.Body.Slice(offset, count));
            offset += count;
        }

        return blocks;
    }

    private static void WriteBlockToSpan(
        Secs1BlockHeader header,
        ReadOnlySpan<byte> payload,
        Span<byte> destination,
        int blockLength)
    {
        destination[0] = (byte)blockLength;
        header.WriteTo(destination.Slice(1, Secs1BlockHeader.HeaderSize));
        if (!payload.IsEmpty)
        {
            payload.CopyTo(destination.Slice(1 + Secs1BlockHeader.HeaderSize, payload.Length));
        }

        ushort checksum = ComputeChecksum(destination.Slice(1, blockLength));
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(1 + blockLength, ChecksumSize), checksum);
    }
}
