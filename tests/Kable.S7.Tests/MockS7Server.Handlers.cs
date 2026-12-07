namespace Kable.S7.Tests;

using System;
using System.Buffers.Binary;
using System.Threading;
using Kable.S7.Protocol;

internal sealed partial class MockS7Server
{
    private S7Frame DispatchFrame(S7Frame frame)
    {
        if (frame.CotpPduType == S7ProtocolConstants.CotpConnectionRequest)
        {
            Interlocked.Increment(ref _cotpConnectCount);
            ParseCotpTsaps(frame.CotpBody.Span);
            return S7PduBuilder.BuildCotpConnectionConfirm(
                destRef: 0x0001,
                sourceRef: 0x0002,
                LastLocalTsap,
                LastRemoteTsap);
        }

        ReadOnlySpan<byte> pdu = frame.S7Pdu.Span;
        ushort pduRef = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(4, 2));
        var param = pdu.Slice(S7ProtocolConstants.S7JobHeaderSize, BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(6, 2)));
        var data = pdu.Slice(S7ProtocolConstants.S7JobHeaderSize + param.Length);

        if (_injectedHeaderError is { } headerErr)
        {
            return BuildAckData(pduRef, param[0], [], [], headerErr.ErrorClass, headerErr.ErrorCode);
        }

        return (S7Function)param[0] switch
        {
            S7Function.SetupComm => HandleSetupComm(pduRef, param),
            S7Function.ReadVar => HandleReadVar(pduRef, param),
            S7Function.WriteVar => HandleWriteVar(pduRef, param, data),
            _ => BuildAckData(pduRef, param[0], [], [], 0x81, 0x04)
        };
    }

    private S7Frame HandleSetupComm(ushort pduRef, ReadOnlySpan<byte> param)
    {
        Interlocked.Increment(ref _setupCommCount);
        ushort maxAmqCalling = BinaryPrimitives.ReadUInt16BigEndian(param.Slice(2, 2));
        ushort maxAmqCalled = BinaryPrimitives.ReadUInt16BigEndian(param.Slice(4, 2));
        ushort requestedPdu = BinaryPrimitives.ReadUInt16BigEndian(param.Slice(6, 2));
        ushort negotiatedPdu = Math.Min(requestedPdu, ServerMaxPduSize);

        byte[] respParam = new byte[8];
        respParam[0] = (byte)S7Function.SetupComm;
        BinaryPrimitives.WriteUInt16BigEndian(respParam.AsSpan(2, 2), maxAmqCalling);
        BinaryPrimitives.WriteUInt16BigEndian(respParam.AsSpan(4, 2), maxAmqCalled);
        BinaryPrimitives.WriteUInt16BigEndian(respParam.AsSpan(6, 2), negotiatedPdu);
        return BuildAckData(pduRef, (byte)S7Function.SetupComm, respParam, []);
    }

    private S7Frame HandleReadVar(ushort pduRef, ReadOnlySpan<byte> param)
    {
        Interlocked.Increment(ref _readRequestCount);
        var (transportSize, count, dbNumber, area, byteOffset, bitOffset) = ParseVarSpec(param.Slice(2));
        byte[] respParam = [(byte)S7Function.ReadVar, 0x01];

        if (_injectedReturnCodes.TryGetValue((area, area == S7Area.DataBlock ? dbNumber : (ushort)0), out var injected))
        {
            return BuildAckData(pduRef, (byte)S7Function.ReadVar, respParam, [(byte)injected, 0x00, 0x00, 0x00]);
        }

        byte[] mem = ResolveAreaBuffer(area, dbNumber);
        if (transportSize == S7TransportSize.Bit)
        {
            bool bitVal = (mem[byteOffset] & (1 << bitOffset)) != 0;
            byte[] bitData = [(byte)S7ReturnCode.Success, (byte)S7DataTransportSize.Bit, 0x00, 0x01, bitVal ? (byte)0x01 : (byte)0x00];
            return BuildAckData(pduRef, (byte)S7Function.ReadVar, respParam, bitData);
        }

        byte[] respData = new byte[4 + count];
        respData[0] = (byte)S7ReturnCode.Success;
        respData[1] = (byte)S7DataTransportSize.ByteWordDWord;
        BinaryPrimitives.WriteUInt16BigEndian(respData.AsSpan(2, 2), (ushort)(count * 8));
        mem.AsSpan(byteOffset, count).CopyTo(respData.AsSpan(4));
        return BuildAckData(pduRef, (byte)S7Function.ReadVar, respParam, respData);
    }

    private S7Frame HandleWriteVar(ushort pduRef, ReadOnlySpan<byte> param, ReadOnlySpan<byte> data)
    {
        Interlocked.Increment(ref _writeRequestCount);
        var (transportSize, count, dbNumber, area, byteOffset, bitOffset) = ParseVarSpec(param.Slice(2));
        byte[] respParam = [(byte)S7Function.WriteVar, 0x01];

        if (_injectedReturnCodes.TryGetValue((area, area == S7Area.DataBlock ? dbNumber : (ushort)0), out var injected))
        {
            return BuildAckData(pduRef, (byte)S7Function.WriteVar, respParam, [(byte)injected]);
        }

        byte[] mem = ResolveAreaBuffer(area, dbNumber);
        ReadOnlySpan<byte> payload = data.Slice(4);
        if (transportSize == S7TransportSize.Bit)
        {
            byte mask = (byte)(1 << bitOffset);
            if (payload[0] != 0) mem[byteOffset] |= mask;
            else mem[byteOffset] &= (byte)~mask;
        }
        else
        {
            payload.Slice(0, count).CopyTo(mem.AsSpan(byteOffset));
        }

        return BuildAckData(pduRef, (byte)S7Function.WriteVar, respParam, [(byte)S7ReturnCode.Success]);
    }

    private void ParseCotpTsaps(ReadOnlySpan<byte> body)
    {
        int offset = 5;
        while (offset + 2 <= body.Length)
        {
            byte code = body[offset];
            byte len = body[offset + 1];
            if (offset + 2 + len > body.Length) break;
            if (code == S7ProtocolConstants.CotpParamSrcTsap && len == 2)
                Volatile.Write(ref _lastLocalTsap, BinaryPrimitives.ReadUInt16BigEndian(body.Slice(offset + 2, 2)));
            else if (code == S7ProtocolConstants.CotpParamDstTsap && len == 2)
                Volatile.Write(ref _lastRemoteTsap, BinaryPrimitives.ReadUInt16BigEndian(body.Slice(offset + 2, 2)));
            offset += 2 + len;
        }
    }

    private byte[] ResolveAreaBuffer(S7Area area, ushort dbNumber) => area switch
    {
        S7Area.DataBlock => _dataBlocks.GetOrAdd(dbNumber, _ => new byte[4096]),
        S7Area.Inputs => _inputs,
        S7Area.Outputs => _outputs,
        S7Area.Flags => _flags,
        _ => throw new InvalidOperationException($"Unsupported S7 area {area}.")
    };

    private static (S7TransportSize Size, ushort Count, ushort Db, S7Area Area, int ByteOffset, byte BitOffset) ParseVarSpec(ReadOnlySpan<byte> item)
    {
        var transportSize = (S7TransportSize)item[3];
        ushort count = BinaryPrimitives.ReadUInt16BigEndian(item.Slice(4, 2));
        ushort db = BinaryPrimitives.ReadUInt16BigEndian(item.Slice(6, 2));
        var area = (S7Area)item[8];
        int bitAddr = (item[9] << 16) | (item[10] << 8) | item[11];
        return (transportSize, count, db, area, bitAddr / 8, (byte)(bitAddr % 8));
    }

    private static S7Frame BuildAckData(ushort pduRef, byte function, ReadOnlySpan<byte> param, ReadOnlySpan<byte> data, byte errClass = 0, byte errCode = 0)
    {
        byte[] actualParam = param.IsEmpty ? [function, 0x00] : param.ToArray();
        byte[] pdu = new byte[S7ProtocolConstants.S7AckDataHeaderSize + actualParam.Length + data.Length];
        pdu[0] = S7ProtocolConstants.S7Magic;
        pdu[1] = (byte)S7Rosctr.AckData;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(4, 2), pduRef);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6, 2), (ushort)actualParam.Length);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(8, 2), (ushort)data.Length);
        pdu[10] = errClass;
        pdu[11] = errCode;
        actualParam.CopyTo(pdu.AsSpan(S7ProtocolConstants.S7AckDataHeaderSize));
        data.CopyTo(pdu.AsSpan(S7ProtocolConstants.S7AckDataHeaderSize + actualParam.Length));
        return S7Frame.CreateCotpData(pdu);
    }
}
