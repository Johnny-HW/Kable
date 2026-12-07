namespace Kable.Xgt.Protocol;

using System;
using System.Buffers.Binary;
using Kable.Exceptions;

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
        if (source.Length < XgtProtocolConstants.HeaderSize)
        {
            throw new ArgumentException(
                $"XGT FEnet header requires at least {XgtProtocolConstants.HeaderSize} bytes.",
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

        ushort plcInfo = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(10, 2));
        var cpuInfo = (XgtCpuInfo)source[12];
        var frameSource = (XgtSourceOfFrame)source[13];
        ushort invokeId = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(14, 2));
        ushort length = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(16, 2));
        byte feNetPosition = source[18];

        return new XgtHeader(plcInfo, cpuInfo, frameSource, invokeId, length, feNetPosition, actualBcc);
    }

    public byte WriteTo(Span<byte> destination)
    {
        if (destination.Length < XgtProtocolConstants.HeaderSize)
        {
            throw new ArgumentException(
                $"Destination buffer requires at least {XgtProtocolConstants.HeaderSize} bytes.",
                nameof(destination));
        }

        XgtProtocolConstants.CompanyId.CopyTo(destination[..XgtProtocolConstants.CompanyIdLength]);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(10, 2), PlcInfo);
        destination[12] = (byte)CpuInfo;
        destination[13] = (byte)Source;
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(14, 2), InvokeId);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(16, 2), Length);
        destination[18] = FEnetPosition;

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
