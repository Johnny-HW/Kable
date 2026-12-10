namespace Kable.Xgt.Protocol;

using System;
using Kable.Exceptions;
using Kable.Generators;

[BinaryPacket(XgtProtocolConstants.HeaderSize)]
internal readonly partial struct XgtHeaderWire
{
    [WireField(10, WireEndianness.Little)]
    public ushort PlcInfo { get; init; }

    [WireField(12)]
    public byte CpuInfo { get; init; }

    [WireField(13)]
    public byte Source { get; init; }

    [WireField(14, WireEndianness.Little)]
    public ushort InvokeId { get; init; }

    [WireField(16, WireEndianness.Little)]
    public ushort Length { get; init; }

    [WireField(18)]
    public byte FEnetPosition { get; init; }
}

[BinaryPacket(8)]
internal readonly partial struct XgtInstructionHeaderWire
{
    [WireField(0, WireEndianness.Little)]
    public ushort Command { get; init; }

    [WireField(2, WireEndianness.Little)]
    public ushort DataType { get; init; }

    [WireField(4, WireEndianness.Little)]
    public ushort Reserved { get; init; }

    [WireField(6, WireEndianness.Little)]
    public ushort BlockCountOrErrorStatus { get; init; }
}

/// <summary>
/// 20-byte LS ELECTRIC XGT FEnet frame header (Little-Endian multi-byte fields).
/// </summary>
public sealed record XgtHeader(
    ushort PlcInfo,
    XgtCpuInfo CpuInfo,
    XgtSourceOfFrame Source,
    ushort InvokeId,
    ushort Length,
    byte FEnetPosition,
    byte Bcc)
{
    public static byte ComputeBcc(ReadOnlySpan<byte> headerBytes)
    {
        if (headerBytes.Length < XgtProtocolConstants.HeaderSize - 1)
        {
            throw new ArgumentException(
                $"BCC computation requires at least {XgtProtocolConstants.HeaderSize - 1} bytes.",
                nameof(headerBytes));
        }

        int sum = 0;
        for (int i = 0; i < XgtProtocolConstants.HeaderSize - 1; i++)
        {
            sum += headerBytes[i];
        }

        return (byte)(sum & 0xFF);
    }

    public static XgtHeader ReadFrom(ReadOnlySpan<byte> source)
    {
        if (!XgtHeaderWire.TryRead(source, out var wire))
        {
            throw new ArgumentException(
                $"XGT FEnet header requires at least {XgtHeaderWire.WireSize} bytes.",
                nameof(source));
        }

        if (!source[..XgtProtocolConstants.CompanyIdLength].SequenceEqual(XgtProtocolConstants.CompanyId))
        {
            throw new ProtocolViolationException("Invalid XGT FEnet Company ID; expected 'LSIS-XGT\\0\\0'.");
        }

        byte expectedBcc = ComputeBcc(source);
        byte actualBcc = source[19];
        if (actualBcc != expectedBcc)
        {
            throw new ProtocolViolationException(
                $"Invalid XGT FEnet header BCC checksum (expected 0x{expectedBcc:X2}, got 0x{actualBcc:X2}).");
        }

        return new XgtHeader(
            wire.PlcInfo,
            (XgtCpuInfo)wire.CpuInfo,
            (XgtSourceOfFrame)wire.Source,
            wire.InvokeId,
            wire.Length,
            wire.FEnetPosition,
            actualBcc);
    }

    public byte WriteTo(Span<byte> destination)
    {
        if (destination.Length < XgtHeaderWire.WireSize)
        {
            throw new ArgumentException(
                $"Destination buffer requires at least {XgtHeaderWire.WireSize} bytes.",
                nameof(destination));
        }

        new XgtHeaderWire
        {
            PlcInfo = PlcInfo,
            CpuInfo = (byte)CpuInfo,
            Source = (byte)Source,
            InvokeId = InvokeId,
            Length = Length,
            FEnetPosition = FEnetPosition,
        }.Write(destination);

        XgtProtocolConstants.CompanyId.CopyTo(destination[..XgtProtocolConstants.CompanyIdLength]);
        byte bcc = ComputeBcc(destination);
        destination[19] = bcc;
        return bcc;
    }
}

/// <summary>
/// Complete LS ELECTRIC XGT FEnet frame containing the 20-byte header and application instruction payload.
/// </summary>
public sealed record XgtFrame(XgtHeader Header, ReadOnlyMemory<byte> Payload)
{
    public ushort InvokeId => Header.InvokeId;

    public static XgtFrame CreateClientFrame(
        ushort invokeId,
        ReadOnlyMemory<byte> payload,
        XgtCpuInfo cpuInfo = XgtCpuInfo.Xgk,
        ushort plcInfo = 0,
        byte feNetPosition = 0)
    {
        if (payload.Length > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Payload length exceeds 65535 bytes.");
        }

        var header = new XgtHeader(
            PlcInfo: plcInfo,
            CpuInfo: cpuInfo,
            Source: XgtSourceOfFrame.ClientToPlc,
            InvokeId: invokeId,
            Length: (ushort)payload.Length,
            FEnetPosition: feNetPosition,
            Bcc: 0);

        return new XgtFrame(header, payload);
    }
}
