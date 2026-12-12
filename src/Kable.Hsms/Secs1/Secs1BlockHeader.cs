namespace Kable.Hsms.Secs1;

using System;
using System.Buffers.Binary;
using Kable.Hsms.Protocol;

/// <summary>
/// 10-byte SEMI E4 SECS-I block header (big-endian network byte order).
/// </summary>
public readonly record struct Secs1BlockHeader(
    bool RBit,
    ushort DeviceId,
    bool WBit,
    byte Stream,
    byte Function,
    bool EBit,
    ushort BlockNumber,
    uint SystemBytes)
{
    public const int HeaderSize = 10;
    public const ushort MaxDeviceId = 0x7FFF;
    public const ushort MaxBlockNumber = 0x7FFF;
    public const byte MaxStream = 0x7F;

    /// <summary>Reads a 10-byte big-endian SECS-I block header from <paramref name="source"/>.</summary>
    public static Secs1BlockHeader ReadFrom(ReadOnlySpan<byte> source)
    {
        if (source.Length < HeaderSize)
        {
            throw new ArgumentException($"SECS-I block header requires at least {HeaderSize} bytes.", nameof(source));
        }

        ushort rawDevice = BinaryPrimitives.ReadUInt16BigEndian(source.Slice(0, 2));
        bool rBit = (rawDevice & 0x8000) != 0;
        ushort deviceId = (ushort)(rawDevice & MaxDeviceId);

        byte hb2 = source[2];
        bool wBit = (hb2 & 0x80) != 0;
        byte stream = (byte)(hb2 & MaxStream);
        byte function = source[3];

        ushort rawBlock = BinaryPrimitives.ReadUInt16BigEndian(source.Slice(4, 2));
        bool eBit = (rawBlock & 0x8000) != 0;
        ushort blockNumber = (ushort)(rawBlock & MaxBlockNumber);

        uint systemBytes = BinaryPrimitives.ReadUInt32BigEndian(source.Slice(6, 4));
        return new Secs1BlockHeader(rBit, deviceId, wBit, stream, function, eBit, blockNumber, systemBytes);
    }

    /// <summary>Writes this 10-byte big-endian SECS-I block header into <paramref name="destination"/>.</summary>
    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < HeaderSize)
        {
            throw new ArgumentException($"SECS-I block header requires at least {HeaderSize} bytes.", nameof(destination));
        }

        ValidateFields(DeviceId, Stream, BlockNumber);

        ushort rawDevice = (ushort)((RBit ? 0x8000 : 0) | (DeviceId & MaxDeviceId));
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(0, 2), rawDevice);

        destination[2] = (byte)((WBit ? 0x80 : 0) | (Stream & MaxStream));
        destination[3] = Function;

        ushort rawBlock = (ushort)((EBit ? 0x8000 : 0) | (BlockNumber & MaxBlockNumber));
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(4, 2), rawBlock);

        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(6, 4), SystemBytes);
    }

    private static void ValidateFields(ushort deviceId, byte stream, ushort blockNumber)
    {
        if (deviceId > MaxDeviceId)
        {
            throw new ArgumentOutOfRangeException(nameof(deviceId), $"SECS-I DeviceId must be 0..{MaxDeviceId}.");
        }

        if (stream > MaxStream)
        {
            throw new ArgumentOutOfRangeException(nameof(stream), $"SECS-I Stream must be 0..{MaxStream}.");
        }

        if (blockNumber > MaxBlockNumber)
        {
            throw new ArgumentOutOfRangeException(nameof(blockNumber), $"SECS-I BlockNumber must be 0..{MaxBlockNumber}.");
        }
    }

    /// <summary>Converts this block header into an equivalent <see cref="HsmsHeader"/> DataMessage header.</summary>
    public HsmsHeader ToHsmsHeader()
        => HsmsHeader.CreateData(DeviceId, Stream, Function, WBit, SystemBytes);

    /// <summary>Creates a <see cref="Secs1BlockHeader"/> from an <see cref="HsmsHeader"/> DataMessage header.</summary>
    public static Secs1BlockHeader FromHsmsHeader(
        HsmsHeader header,
        bool rBit,
        bool eBit,
        ushort blockNumber)
    {
        if (header.SType != HsmsSType.DataMessage)
        {
            throw new ArgumentException("Only HSMS DataMessage headers can be mapped to SECS-I.", nameof(header));
        }

        if (header.SessionId > MaxDeviceId)
        {
            throw new ArgumentOutOfRangeException(nameof(header), $"SECS-I DeviceId must be 0..{MaxDeviceId}.");
        }

        if (blockNumber > MaxBlockNumber)
        {
            throw new ArgumentOutOfRangeException(nameof(blockNumber), $"SECS-I BlockNumber must be 0..{MaxBlockNumber}.");
        }

        return new Secs1BlockHeader(
            rBit,
            header.SessionId,
            header.WBit,
            header.Stream,
            header.Function,
            eBit,
            blockNumber,
            header.SystemBytes);
    }
}
