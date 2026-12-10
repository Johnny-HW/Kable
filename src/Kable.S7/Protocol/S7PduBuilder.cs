namespace Kable.S7.Protocol;

using System;
using System.Buffers.Binary;

/// <summary>
/// Builders for COTP connection frames and S7comm Job PDUs (Big-Endian).
/// </summary>
public static class S7PduBuilder
{
    public static ushort CalculateRemoteTsap(
        int rack,
        int slot,
        S7ConnectionType connectionType = S7ConnectionType.Pg)
    {
        if (rack is < 0 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(rack), "S7 rack must be between 0 and 7.");
        }

        if (slot is < 0 or > 31)
        {
            throw new ArgumentOutOfRangeException(nameof(slot), "S7 slot must be between 0 and 31.");
        }

        return (ushort)(((byte)connectionType << 8) | ((rack & 0x07) << 5) | (slot & 0x1F));
    }

    public static S7Frame BuildCotpConnectionRequest(
        ushort localTsap,
        ushort remoteTsap,
        byte tpduSizeCode = S7ProtocolConstants.DefaultCotpTpduSizeCode,
        ushort sourceRef = 0x0001)
    {
        byte[] body = BuildCotpConnectBody(destRef: 0x0000, sourceRef, localTsap, remoteTsap, tpduSizeCode);
        return S7Frame.CreateCotpControl(S7ProtocolConstants.CotpConnectionRequest, body);
    }

    public static S7Frame BuildCotpConnectionConfirm(
        ushort destRef,
        ushort sourceRef,
        ushort localTsap,
        ushort remoteTsap,
        byte tpduSizeCode = S7ProtocolConstants.DefaultCotpTpduSizeCode)
    {
        byte[] body = BuildCotpConnectBody(destRef, sourceRef, localTsap, remoteTsap, tpduSizeCode);
        return S7Frame.CreateCotpControl(S7ProtocolConstants.CotpConnectionConfirm, body);
    }

    public static S7Frame BuildSetupCommRequest(
        ushort pduReference,
        ushort pduSize,
        ushort maxAmqCalling = 1,
        ushort maxAmqCalled = 1)
    {
        byte[] pdu = new byte[S7ProtocolConstants.S7JobHeaderSize + S7ProtocolConstants.S7SetupCommParamSize];
        WriteJobHeader(pdu, pduReference, paramLength: S7ProtocolConstants.S7SetupCommParamSize, dataLength: 0);

        Span<byte> param = pdu.AsSpan(S7ProtocolConstants.S7JobHeaderSize);
        param[0] = (byte)S7Function.SetupComm;
        param[1] = 0x00;
        BinaryPrimitives.WriteUInt16BigEndian(param.Slice(2, 2), maxAmqCalling);
        BinaryPrimitives.WriteUInt16BigEndian(param.Slice(4, 2), maxAmqCalled);
        BinaryPrimitives.WriteUInt16BigEndian(param.Slice(6, 2), pduSize);

        return S7Frame.CreateCotpData(pdu);
    }

    public static S7Frame BuildReadVarRequest(
        ushort pduReference,
        S7Area area,
        ushort dbNumber,
        int byteOffset,
        byte bitOffset,
        S7TransportSize transportSize,
        ushort count)
    {
        ValidateAddressArgs(area, dbNumber, byteOffset, bitOffset);
        const ushort paramLength = 2 + S7ProtocolConstants.S7VarSpecItemSize;
        byte[] pdu = new byte[S7ProtocolConstants.S7JobHeaderSize + paramLength];
        WriteJobHeader(pdu, pduReference, paramLength, dataLength: 0);

        Span<byte> param = pdu.AsSpan(S7ProtocolConstants.S7JobHeaderSize);
        param[0] = (byte)S7Function.ReadVar;
        param[1] = 0x01;
        WriteVarSpecItem(param.Slice(2, S7ProtocolConstants.S7VarSpecItemSize), area, dbNumber, byteOffset, bitOffset, transportSize, count);

        return S7Frame.CreateCotpData(pdu);
    }

    public static S7Frame BuildWriteVarRequest(
        ushort pduReference,
        S7Area area,
        ushort dbNumber,
        int byteOffset,
        byte bitOffset,
        S7TransportSize transportSize,
        ushort itemCount,
        S7DataTransportSize dataTransportSize,
        ReadOnlySpan<byte> data)
    {
        ValidateAddressArgs(area, dbNumber, byteOffset, bitOffset);
        const ushort paramLength = 2 + S7ProtocolConstants.S7VarSpecItemSize;
        ushort dataLength = checked((ushort)(4 + data.Length));
        byte[] pdu = new byte[S7ProtocolConstants.S7JobHeaderSize + paramLength + dataLength];
        WriteJobHeader(pdu, pduReference, paramLength, dataLength);

        Span<byte> param = pdu.AsSpan(S7ProtocolConstants.S7JobHeaderSize);
        param[0] = (byte)S7Function.WriteVar;
        param[1] = 0x01;
        WriteVarSpecItem(param.Slice(2, S7ProtocolConstants.S7VarSpecItemSize), area, dbNumber, byteOffset, bitOffset, transportSize, itemCount);

        Span<byte> dataSpan = pdu.AsSpan(S7ProtocolConstants.S7JobHeaderSize + paramLength);
        dataSpan[0] = (byte)S7ReturnCode.Reserved;
        dataSpan[1] = (byte)dataTransportSize;
        ushort encodedDataLength = dataTransportSize is S7DataTransportSize.ByteWordDWord or S7DataTransportSize.Integer
            ? checked((ushort)(data.Length * 8))
            : checked((ushort)data.Length);
        BinaryPrimitives.WriteUInt16BigEndian(dataSpan.Slice(2, 2), encodedDataLength);
        data.CopyTo(dataSpan.Slice(4));

        return S7Frame.CreateCotpData(pdu);
    }

    private static byte[] BuildCotpConnectBody(
        ushort destRef,
        ushort sourceRef,
        ushort localTsap,
        ushort remoteTsap,
        byte tpduSizeCode)
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(0, 2), destRef);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2, 2), sourceRef);
        body[4] = 0x00;

        body[5] = S7ProtocolConstants.CotpParamTpduSize;
        body[6] = 0x01;
        body[7] = tpduSizeCode;

        body[8] = S7ProtocolConstants.CotpParamSrcTsap;
        body[9] = 0x02;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(10, 2), localTsap);

        body[12] = S7ProtocolConstants.CotpParamDstTsap;
        body[13] = 0x02;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(14, 2), remoteTsap);

        return body;
    }

    internal static void WriteJobHeader(Span<byte> pdu, ushort pduReference, ushort paramLength, ushort dataLength)
    {
        pdu[0] = S7ProtocolConstants.S7Magic;
        pdu[1] = (byte)S7Rosctr.Job;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.Slice(2, 2), 0x0000);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.Slice(4, 2), pduReference);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.Slice(6, 2), paramLength);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.Slice(8, 2), dataLength);
    }

    internal static void WriteVarSpecItem(
        Span<byte> dest,
        S7Area area,
        ushort dbNumber,
        int byteOffset,
        byte bitOffset,
        S7TransportSize transportSize,
        ushort count)
    {
        int bitAddress = (byteOffset * 8) + bitOffset;
        dest[0] = S7ProtocolConstants.S7VarSpecType;
        dest[1] = S7ProtocolConstants.S7VarSpecLength;
        dest[2] = S7ProtocolConstants.S7SyntaxIdAny;
        dest[3] = (byte)transportSize;
        BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(4, 2), count);
        BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(6, 2), area == S7Area.DataBlock ? dbNumber : (ushort)0);
        dest[8] = (byte)area;
        dest[9] = (byte)((bitAddress >> 16) & 0xFF);
        dest[10] = (byte)((bitAddress >> 8) & 0xFF);
        dest[11] = (byte)(bitAddress & 0xFF);
    }

    internal static void ValidateAddressArgs(S7Area area, ushort dbNumber, int byteOffset, byte bitOffset)
    {
        if (area == S7Area.DataBlock && dbNumber == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dbNumber), "DB number must be >= 1 for DataBlock access.");
        }

        if (byteOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteOffset), "Byte offset must be non-negative.");
        }

        if (bitOffset > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(bitOffset), "Bit offset must be between 0 and 7.");
        }

        if (((long)byteOffset * 8 + bitOffset) > S7ProtocolConstants.MaxBitAddress)
        {
            throw new ArgumentOutOfRangeException(nameof(byteOffset), "S7 bit address exceeds 24-bit maximum.");
        }
    }
}
