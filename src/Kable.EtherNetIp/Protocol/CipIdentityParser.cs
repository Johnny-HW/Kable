namespace Kable.EtherNetIp.Protocol;

using System;
using System.Buffers.Binary;
using System.Text;

/// <summary>
/// Parses ODVA CIP Identity Object (Class 0x01) payloads from ListIdentity and GetAttributesAll replies.
/// </summary>
public static class CipIdentityParser
{
    public static EtherNetIpIdentity ParseListIdentityPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2)
        {
            throw new EtherNetIpException("ListIdentity reply is empty.");
        }

        ushort itemCount = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
        int offset = 2;

        for (int i = 0; i < itemCount; i++)
        {
            if (offset + 4 > payload.Length)
            {
                throw new EtherNetIpException("Truncated CPF item in ListIdentity reply.");
            }

            var itemType = (CipCpfItemType)BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offset, 2));
            ushort itemLength = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(offset + 2, 2));
            offset += 4;

            if (offset + itemLength > payload.Length)
            {
                throw new EtherNetIpException("Truncated ListIdentity item payload.");
            }

            if (itemType == CipCpfItemType.ListIdentityResponse)
            {
                var item = payload.Slice(offset, itemLength);
                if (item.Length < 33)
                {
                    throw new EtherNetIpException("ListIdentity item payload is shorter than minimum 33 bytes.");
                }

                ushort encapVersion = BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(0, 2));
                // Bytes 2..17 are the 16-byte SocketAddress structure; Identity attributes start at offset 18.
                return ParseIdentityBody(item.Slice(18), encapVersion);
            }

            offset += itemLength;
        }

        throw new EtherNetIpException("ListIdentity reply did not contain a CIP Identity item (0x000C).");
    }

    public static EtherNetIpIdentity ParseIdentityBody(
        ReadOnlySpan<byte> identityAttributes,
        ushort encapsulationProtocolVersion = 1)
    {
        if (identityAttributes.Length < 15)
        {
            throw new EtherNetIpException("CIP Identity payload is shorter than minimum 15 bytes.");
        }

        ushort vendorId = BinaryPrimitives.ReadUInt16LittleEndian(identityAttributes.Slice(0, 2));
        ushort deviceType = BinaryPrimitives.ReadUInt16LittleEndian(identityAttributes.Slice(2, 2));
        ushort productCode = BinaryPrimitives.ReadUInt16LittleEndian(identityAttributes.Slice(4, 2));
        byte revMajor = identityAttributes[6];
        byte revMinor = identityAttributes[7];
        ushort status = BinaryPrimitives.ReadUInt16LittleEndian(identityAttributes.Slice(8, 2));
        uint serialNumber = BinaryPrimitives.ReadUInt32LittleEndian(identityAttributes.Slice(10, 4));
        byte nameLen = identityAttributes[14];

        if (identityAttributes.Length < 15 + nameLen)
        {
            throw new EtherNetIpException("Truncated ProductName in CIP Identity payload.");
        }

        string productName = nameLen == 0
            ? string.Empty
            : Encoding.UTF8.GetString(identityAttributes.Slice(15, nameLen));

        byte state = identityAttributes.Length > 15 + nameLen
            ? identityAttributes[15 + nameLen]
            : (byte)0;

        return new EtherNetIpIdentity(
            vendorId,
            deviceType,
            productCode,
            revMajor,
            revMinor,
            status,
            serialNumber,
            productName,
            state,
            encapsulationProtocolVersion);
    }
}
