namespace Kable.Melsec.Protocol;

using System;
using System.Buffers;
using System.Buffers.Binary;

/// <summary>
/// Shared binary wire helpers for SLMP 3E/4E headers, QnA/iQ-R device specifiers, and 4-bit nibble packing.
/// </summary>
internal static class SlmpFrameCodecHelper
{
    internal const ushort Request3ESubheader = 0x0050;
    internal const ushort Response3ESubheader = 0x00D0;
    internal const ushort Request4ESubheader = 0x0054;
    internal const ushort Response4ESubheader = 0x00D4;

    internal const int AccessRoute3ELength = 9;
    internal const int AccessRoute4ELength = 13;
    internal const int RequestCommandHeaderLength = 6;
    internal const int ResponseEndCodeLength = 2;

    internal static ushort GetSubcommand(MelsecSeries series, bool isBitAccess) => (series, isBitAccess) switch
    {
        (MelsecSeries.QnA_L, false) => 0x0000,
        (MelsecSeries.QnA_L, true) => 0x0001,
        (MelsecSeries.IqR, false) => 0x0002,
        (MelsecSeries.IqR, true) => 0x0003,
        _ => throw new ArgumentOutOfRangeException(nameof(series), $"Unsupported MELSEC series '{series}'.")
    };

    internal static int GetDeviceSpecifierLength(MelsecSeries series) =>
        series == MelsecSeries.IqR ? 8 : 6;

    internal static void WriteDeviceSpecifier(
        Span<byte> destination,
        MelsecDeviceCode device,
        int headDeviceNo,
        ushort devicePoints,
        MelsecSeries series)
    {
        if (series == MelsecSeries.IqR)
        {
            if (headDeviceNo < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(headDeviceNo), "Head device number cannot be negative.");
            }

            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(0, 4), headDeviceNo);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), (ushort)device);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6, 2), devicePoints);
            return;
        }

        if (headDeviceNo < 0 || headDeviceNo > 0xFFFFFF)
        {
            throw new ArgumentOutOfRangeException(nameof(headDeviceNo), "QnA/L head device number must be in range 0..0xFFFFFF.");
        }

        destination[0] = (byte)(headDeviceNo & 0xFF);
        destination[1] = (byte)((headDeviceNo >> 8) & 0xFF);
        destination[2] = (byte)((headDeviceNo >> 16) & 0xFF);
        destination[3] = (byte)device;
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), devicePoints);
    }

    internal static void PackBits(ReadOnlySpan<bool> values, Span<byte> destination)
    {
        destination.Clear();
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i])
            {
                destination[i / 2] |= (i % 2 == 0) ? (byte)0x10 : (byte)0x01;
            }
        }
    }

    internal static bool[] UnpackBits(ReadOnlySpan<byte> source, int bitCount)
    {
        int expectedBytes = (bitCount + 1) / 2;
        if (source.Length != expectedBytes)
        {
            throw new MelsecException(
                $"MELSEC bit read response length {source.Length} does not match expected {expectedBytes} bytes for {bitCount} bits.");
        }

        bool[] bits = new bool[bitCount];
        for (int i = 0; i < bitCount; i++)
        {
            byte mask = (i % 2 == 0) ? (byte)0xF0 : (byte)0x0F;
            bits[i] = (source[i / 2] & mask) != 0;
        }

        return bits;
    }

    internal static int GetHeaderLength(Slmp3EFrame frame) =>
        frame.Is4E ? AccessRoute4ELength : AccessRoute3ELength;

    internal static void WriteAccessRoute(Span<byte> span, Slmp3EFrame message, ushort lengthField)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(0, 2), message.Subheader);
        int offset = 2;
        if (message.Is4E)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(offset, 2), message.SerialNo);
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(offset + 2, 2), message.Reserved);
            offset += 4;
        }

        span[offset] = message.NetworkNo;
        span[offset + 1] = message.PcNo;
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(offset + 2, 2), message.DestModuleIo);
        span[offset + 4] = message.DestModuleStation;
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(offset + 5, 2), lengthField);
    }

    internal static Slmp3EFrame DecodeRequestBody(
        ReadOnlySequence<byte> buffer,
        int headerLength,
        ushort subheader,
        ushort serialNo,
        ushort reserved,
        byte netNo,
        byte pcNo,
        ushort destIo,
        byte destStation,
        ushort lengthField)
    {
        Span<byte> commandHeader = stackalloc byte[RequestCommandHeaderLength];
        buffer.Slice(headerLength, RequestCommandHeaderLength).CopyTo(commandHeader);

        ushort timer = BinaryPrimitives.ReadUInt16LittleEndian(commandHeader.Slice(0, 2));
        ushort command = BinaryPrimitives.ReadUInt16LittleEndian(commandHeader.Slice(2, 2));
        ushort subcommand = BinaryPrimitives.ReadUInt16LittleEndian(commandHeader.Slice(4, 2));

        int dataLength = lengthField - RequestCommandHeaderLength;
        ReadOnlyMemory<byte> data = CopyPayload(buffer, headerLength + RequestCommandHeaderLength, dataLength);

        return new Slmp3EFrame(
            subheader: subheader,
            networkNo: netNo,
            pcNo: pcNo,
            destModuleIo: destIo,
            destModuleStation: destStation,
            monitoringTimerOrEndCode: timer,
            command: command,
            subcommand: subcommand,
            data: data,
            serialNo: serialNo,
            reserved: reserved);
    }

    internal static Slmp3EFrame DecodeResponseBody(
        ReadOnlySequence<byte> buffer,
        int headerLength,
        ushort subheader,
        ushort serialNo,
        ushort reserved,
        byte netNo,
        byte pcNo,
        ushort destIo,
        byte destStation,
        ushort lengthField)
    {
        Span<byte> endCodeBytes = stackalloc byte[ResponseEndCodeLength];
        buffer.Slice(headerLength, ResponseEndCodeLength).CopyTo(endCodeBytes);
        ushort endCode = BinaryPrimitives.ReadUInt16LittleEndian(endCodeBytes);

        int dataLength = lengthField - ResponseEndCodeLength;
        ReadOnlyMemory<byte> data = CopyPayload(buffer, headerLength + ResponseEndCodeLength, dataLength);

        return new Slmp3EFrame(
            subheader: subheader,
            networkNo: netNo,
            pcNo: pcNo,
            destModuleIo: destIo,
            destModuleStation: destStation,
            monitoringTimerOrEndCode: endCode,
            command: 0,
            subcommand: 0,
            data: data,
            serialNo: serialNo,
            reserved: reserved);
    }

    private static ReadOnlyMemory<byte> CopyPayload(ReadOnlySequence<byte> buffer, int start, int dataLength)
    {
        if (dataLength <= 0)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        return buffer.Slice(start, dataLength).ToArray();
    }
}
