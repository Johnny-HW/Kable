namespace Kable.S7.Protocol;

using System;
using System.Buffers.Binary;

/// <summary>Negotiated parameters returned by S7 SetupCommunication AckData.</summary>
public readonly record struct S7SetupCommResult(ushort MaxAmqCalling, ushort MaxAmqCalled, ushort PduSize);

/// <summary>
/// Parsers and validators for COTP ConnectionConfirm and S7comm AckData response PDUs.
/// </summary>
public static class S7PduParser
{
    public static void ParseCotpConnectionConfirm(S7Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.CotpPduType != S7ProtocolConstants.CotpConnectionConfirm)
        {
            throw new S7Exception(
                $"Expected COTP ConnectionConfirm (0xD0) but received 0x{frame.CotpPduType:X2}.");
        }

        if (frame.CotpBody.Length < 5)
        {
            throw new S7Exception("Truncated COTP ConnectionConfirm body.");
        }
    }

    public static S7SetupCommResult ParseSetupCommResponse(S7Frame frame, ushort expectedPduReference)
    {
        ValidateAckData(frame, expectedPduReference, S7Function.SetupComm, out var param, out _);
        if (param.Length < S7ProtocolConstants.S7SetupCommParamSize)
        {
            throw new S7Exception("Truncated S7 SetupCommunication response parameter block.");
        }

        ushort maxAmqCalling = BinaryPrimitives.ReadUInt16BigEndian(param.Slice(2, 2));
        ushort maxAmqCalled = BinaryPrimitives.ReadUInt16BigEndian(param.Slice(4, 2));
        ushort pduSize = BinaryPrimitives.ReadUInt16BigEndian(param.Slice(6, 2));

        if (pduSize <= S7ProtocolConstants.S7WriteVarRequestOverhead)
        {
            throw new S7Exception($"Negotiated S7 PDU size ({pduSize}) is too small for variable access.");
        }

        return new S7SetupCommResult(maxAmqCalling, maxAmqCalled, pduSize);
    }

    public static byte[] ParseReadVarResponse(S7Frame frame, ushort expectedPduReference)
    {
        ValidateAckData(frame, expectedPduReference, S7Function.ReadVar, out var param, out var data);
        if (param.Length < 2 || param[1] < 1)
        {
            throw new S7Exception("S7 ReadVar response did not contain any result items.");
        }

        if (data.Length < 1)
        {
            throw new S7Exception("S7 ReadVar response data section is empty.");
        }

        var returnCode = (S7ReturnCode)data[0];
        if (returnCode != S7ReturnCode.Success)
        {
            throw new S7Exception(
                $"S7 ReadVar failed with item return code 0x{(byte)returnCode:X2} ({returnCode}).",
                returnCode: returnCode);
        }

        if (data.Length < 4)
        {
            throw new S7Exception("S7 ReadVar response data item header is truncated.");
        }

        var transportSize = (S7DataTransportSize)data[1];
        ushort rawLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(2, 2));
        int byteLength = transportSize is S7DataTransportSize.ByteWordDWord or S7DataTransportSize.Integer
            ? (rawLength + 7) / 8
            : rawLength;

        if (4 + byteLength > data.Length)
        {
            throw new S7Exception(
                $"S7 ReadVar response data payload ({byteLength} bytes) exceeds available data ({data.Length - 4} bytes).");
        }

        return data.Slice(4, byteLength).ToArray();
    }

    public static void ParseWriteVarResponse(S7Frame frame, ushort expectedPduReference)
    {
        ValidateAckData(frame, expectedPduReference, S7Function.WriteVar, out var param, out var data);
        if (param.Length < 2 || param[1] < 1)
        {
            throw new S7Exception("S7 WriteVar response did not contain any result items.");
        }

        if (data.Length < 1)
        {
            throw new S7Exception("S7 WriteVar response data section is empty.");
        }

        var returnCode = (S7ReturnCode)data[0];
        if (returnCode != S7ReturnCode.Success)
        {
            throw new S7Exception(
                $"S7 WriteVar failed with item return code 0x{(byte)returnCode:X2} ({returnCode}).",
                returnCode: returnCode);
        }
    }

    internal static void ValidateAckData(
        S7Frame frame,
        ushort expectedPduReference,
        S7Function expectedFunction,
        out ReadOnlySpan<byte> param,
        out ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!frame.IsCotpData)
        {
            throw new S7Exception($"Expected COTP DT (0xF0) frame but received 0x{frame.CotpPduType:X2}.");
        }

        ReadOnlySpan<byte> pdu = frame.S7Pdu.Span;
        if (pdu.Length < S7ProtocolConstants.S7AckDataHeaderSize)
        {
            throw new S7Exception($"S7 AckData PDU is shorter than {S7ProtocolConstants.S7AckDataHeaderSize} bytes.");
        }

        if (pdu[0] != S7ProtocolConstants.S7Magic)
        {
            throw new S7Exception($"Invalid S7 magic byte 0x{pdu[0]:X2}.");
        }

        if (pdu[1] != (byte)S7Rosctr.AckData)
        {
            throw new S7Exception($"Expected S7 AckData (0x03) but received ROSCTR 0x{pdu[1]:X2}.");
        }

        ushort pduRef = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(4, 2));
        if (pduRef != expectedPduReference)
        {
            throw new S7Exception($"S7 PDU reference mismatch: expected {expectedPduReference}, received {pduRef}.");
        }

        ushort paramLen = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(6, 2));
        ushort dataLen = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(8, 2));
        byte errorClass = pdu[10];
        byte errorCode = pdu[11];

        if (errorClass != 0 || errorCode != 0)
        {
            throw new S7Exception(
                $"S7 PDU error (ErrorClass=0x{errorClass:X2}, ErrorCode=0x{errorCode:X2}).",
                errorClass,
                errorCode);
        }

        if (S7ProtocolConstants.S7AckDataHeaderSize + paramLen + dataLen > pdu.Length)
        {
            throw new S7Exception("S7 AckData PDU length fields exceed received S7 payload.");
        }

        param = pdu.Slice(S7ProtocolConstants.S7AckDataHeaderSize, paramLen);
        data = pdu.Slice(S7ProtocolConstants.S7AckDataHeaderSize + paramLen, dataLen);

        if (param.IsEmpty || param[0] != (byte)expectedFunction)
        {
            byte actualFunc = param.IsEmpty ? (byte)0 : param[0];
            throw new S7Exception(
                $"Unexpected S7 response function 0x{actualFunc:X2}; expected 0x{(byte)expectedFunction:X2}.");
        }
    }
}
