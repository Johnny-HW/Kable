namespace Kable.EtherNetIp.Protocol;

using System;
using System.Buffers.Binary;

/// <summary>Common Packet Format (CPF) item type identifiers.</summary>
public enum CipCpfItemType : ushort
{
    NullAddress = 0x0000,
    ListIdentityResponse = 0x000C,
    ConnectedAddress = 0x00A1,
    ConnectedData = 0x00B1,
    UnconnectedData = 0x00B2
}

/// <summary>Standard ODVA CIP service codes.</summary>
public enum CipServiceCode : byte
{
    GetAttributesAll = 0x01,
    GetAttributeSingle = 0x0E,
    SetAttributeSingle = 0x10,
    ForwardClose = 0x4E,
    ForwardOpen = 0x54
}

/// <summary>Parsed CIP explicit message reply.</summary>
public sealed record CipReply(
    byte Service,
    byte GeneralStatus,
    ReadOnlyMemory<ushort> AdditionalStatus,
    ReadOnlyMemory<byte> Data)
{
    public bool IsSuccess => GeneralStatus == 0x00;
}

/// <summary>
/// Vendor-agnostic ODVA CIP EPATH, Common Packet Format (CPF), and explicit messaging helpers.
/// </summary>
public static class CipProtocol
{
    public const ushort IdentityClassId = 0x0001;
    public const ushort AssemblyClassId = 0x0004;
    public const ushort AssemblyDataAttributeId = 0x0003;

    public const byte SegmentClass8Bit = 0x20;
    public const byte SegmentClass16Bit = 0x21;
    public const byte SegmentInstance8Bit = 0x24;
    public const byte SegmentInstance16Bit = 0x25;
    public const byte SegmentAttribute8Bit = 0x30;
    public const byte SegmentAttribute16Bit = 0x31;

    public static byte[] BuildEpath(ushort classId, ushort instanceId, ushort? attributeId = null)
    {
        int size = (classId <= byte.MaxValue ? 2 : 4)
            + (instanceId <= byte.MaxValue ? 2 : 4)
            + (attributeId.HasValue ? (attributeId.Value <= byte.MaxValue ? 2 : 4) : 0);

        byte[] epath = new byte[size];
        int offset = WriteLogicalSegment(epath.AsSpan(), 0, SegmentClass8Bit, SegmentClass16Bit, classId);
        offset = WriteLogicalSegment(epath.AsSpan(), offset, SegmentInstance8Bit, SegmentInstance16Bit, instanceId);

        if (attributeId.HasValue)
        {
            WriteLogicalSegment(epath.AsSpan(), offset, SegmentAttribute8Bit, SegmentAttribute16Bit, attributeId.Value);
        }

        return epath;
    }

    public static byte[] BuildCipRequest(
        byte service,
        ushort classId,
        ushort instanceId,
        ushort? attributeId = null,
        ReadOnlySpan<byte> requestData = default)
    {
        byte[] epath = BuildEpath(classId, instanceId, attributeId);
        byte pathWords = checked((byte)(epath.Length / 2));

        byte[] buffer = new byte[2 + epath.Length + requestData.Length];
        buffer[0] = service;
        buffer[1] = pathWords;
        epath.CopyTo(buffer.AsSpan(2));

        if (!requestData.IsEmpty)
        {
            requestData.CopyTo(buffer.AsSpan(2 + epath.Length));
        }

        return buffer;
    }

    public static byte[] BuildSendRRDataPayload(
        ReadOnlySpan<byte> cipRequest,
        uint interfaceHandle = 0,
        ushort timeout = 0)
    {
        byte[] payload = new byte[16 + cipRequest.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), interfaceHandle);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), timeout);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8, 2), (ushort)CipCpfItemType.NullAddress);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(10, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(12, 2), (ushort)CipCpfItemType.UnconnectedData);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(14, 2), checked((ushort)cipRequest.Length));
        cipRequest.CopyTo(payload.AsSpan(16));
        return payload;
    }

    public static CipReply ParseSendRRDataReply(ReadOnlySpan<byte> encapsulationData)
    {
        if (encapsulationData.Length < 8)
        {
            throw new EtherNetIpException("SendRRData reply is shorter than the 8-byte CPF header.");
        }

        ushort itemCount = BinaryPrimitives.ReadUInt16LittleEndian(encapsulationData.Slice(6, 2));
        int offset = 8;

        for (int i = 0; i < itemCount; i++)
        {
            if (offset + 4 > encapsulationData.Length)
            {
                throw new EtherNetIpException("Truncated CPF item header in SendRRData reply.");
            }

            var itemType = (CipCpfItemType)BinaryPrimitives.ReadUInt16LittleEndian(encapsulationData.Slice(offset, 2));
            ushort itemLength = BinaryPrimitives.ReadUInt16LittleEndian(encapsulationData.Slice(offset + 2, 2));
            offset += 4;

            if (offset + itemLength > encapsulationData.Length)
            {
                throw new EtherNetIpException("Truncated CPF item payload in SendRRData reply.");
            }

            if (itemType == CipCpfItemType.UnconnectedData || itemType == CipCpfItemType.ConnectedData)
            {
                return ParseCipReply(encapsulationData.Slice(offset, itemLength));
            }

            offset += itemLength;
        }

        throw new EtherNetIpException("SendRRData reply did not contain a CIP data item (0x00B2/0x00B1).");
    }

    public static CipReply ParseCipReply(ReadOnlySpan<byte> cipPayload)
    {
        if (cipPayload.Length < 4)
        {
            throw new EtherNetIpException("CIP reply is shorter than the 4-byte reply header.");
        }

        byte service = cipPayload[0];
        byte generalStatus = cipPayload[2];
        byte additionalWords = cipPayload[3];
        int additionalBytes = additionalWords * 2;

        if (cipPayload.Length < 4 + additionalBytes)
        {
            throw new EtherNetIpException("Truncated CIP additional status words.");
        }

        ushort[] additionalStatus = additionalWords == 0 ? [] : new ushort[additionalWords];
        for (int i = 0; i < additionalWords; i++)
        {
            additionalStatus[i] = BinaryPrimitives.ReadUInt16LittleEndian(cipPayload.Slice(4 + (i * 2), 2));
        }

        ReadOnlyMemory<byte> data = cipPayload.Length > 4 + additionalBytes
            ? cipPayload.Slice(4 + additionalBytes).ToArray()
            : ReadOnlyMemory<byte>.Empty;

        return new CipReply(service, generalStatus, additionalStatus, data);
    }

    public static void ValidateReply(CipReply reply, byte requestService, ushort classId, ushort instanceId)
    {
        ArgumentNullException.ThrowIfNull(reply);
        byte expectedReplyService = (byte)(requestService | 0x80);
        if (reply.Service != expectedReplyService)
        {
            throw new EtherNetIpException(
                $"Unexpected CIP reply service 0x{reply.Service:X2} (expected 0x{expectedReplyService:X2}).",
                cipGeneralStatus: reply.GeneralStatus,
                cipAdditionalStatus: reply.AdditionalStatus.ToArray());
        }

        if (!reply.IsSuccess)
        {
            throw new EtherNetIpException(
                $"CIP service 0x{requestService:X2} on Class 0x{classId:X2}/Instance {instanceId} failed with GeneralStatus 0x{reply.GeneralStatus:X2}.",
                cipGeneralStatus: reply.GeneralStatus,
                cipAdditionalStatus: reply.AdditionalStatus.ToArray());
        }
    }

    public static void EnsureEncapsulationSuccess(EipFrame reply, EipCommand expectedCommand)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.Header.Command != expectedCommand)
        {
            throw new EtherNetIpException(
                $"Unexpected EtherNet/IP response command {reply.Header.Command} (expected {expectedCommand}).",
                encapsulationStatus: reply.Header.Status);
        }

        if (reply.Header.Status != 0)
        {
            throw new EtherNetIpException(
                $"EtherNet/IP command {expectedCommand} failed with status 0x{reply.Header.Status:X8}.",
                encapsulationStatus: reply.Header.Status);
        }
    }

    private static int WriteLogicalSegment(Span<byte> dest, int offset, byte tag8Bit, byte tag16Bit, ushort value)
    {
        if (value <= byte.MaxValue)
        {
            dest[offset] = tag8Bit;
            dest[offset + 1] = (byte)value;
            return offset + 2;
        }

        dest[offset] = tag16Bit;
        dest[offset + 1] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(offset + 2, 2), value);
        return offset + 4;
    }
}
