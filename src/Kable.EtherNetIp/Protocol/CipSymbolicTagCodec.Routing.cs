namespace Kable.EtherNetIp.Protocol;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;

public static partial class CipSymbolicTagCodec
{
    public static byte[] BuildMultipleServicePacket(IReadOnlyList<ReadOnlyMemory<byte>> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            throw new ArgumentException("Multiple service packet requires at least one request.", nameof(requests));
        }

        int tableSize = 2 + (requests.Count * 2);
        int payloadSize = tableSize;
        for (int i = 0; i < requests.Count; i++)
        {
            payloadSize += requests[i].Length;
        }

        byte[] data = new byte[payloadSize];
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0, 2), checked((ushort)requests.Count));
        int runningOffset = tableSize;
        for (int i = 0; i < requests.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2 + (i * 2), 2), checked((ushort)runningOffset));
            requests[i].Span.CopyTo(data.AsSpan(runningOffset));
            runningOffset += requests[i].Length;
        }

        return CipProtocol.BuildCipRequest(
            (byte)CipServiceCode.MultipleServicePacket,
            CipProtocol.MessageRouterClassId,
            instanceId: 1,
            attributeId: null,
            data);
    }

    public static IReadOnlyList<CipReply> ParseMultipleServiceReply(CipReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var data = reply.Data.Span;
        if (data.Length < 2)
        {
            throw new EtherNetIpException("MultipleServicePacket reply is too short.");
        }

        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2));
        if (data.Length < 2 + (count * 2))
        {
            throw new EtherNetIpException("MultipleServicePacket reply offset table is truncated.");
        }

        var offsets = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            offsets[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2 + (i * 2), 2));
        }

        var replies = new CipReply[count];
        for (int i = 0; i < count; i++)
        {
            int start = offsets[i];
            int end = i + 1 < count ? offsets[i + 1] : data.Length;
            if (start > end || end > data.Length)
            {
                throw new EtherNetIpException("MultipleServicePacket reply contains invalid item offset.");
            }

            replies[i] = CipProtocol.ParseCipReply(data.Slice(start, end - start));
        }

        return replies;
    }

    public static byte[] WrapUnconnectedSend(
        ReadOnlySpan<byte> embeddedCipRequest,
        ReadOnlySpan<byte> routePath,
        byte priorityTimeTick = 0x0A,
        byte timeoutTicks = 0x05)
    {
        if (routePath.Length == 0 || (routePath.Length & 1) != 0)
        {
            throw new ArgumentException("RoutePath must be non-empty and even-byte aligned.", nameof(routePath));
        }

        int pad = embeddedCipRequest.Length & 1;
        byte[] data = new byte[4 + embeddedCipRequest.Length + pad + 2 + routePath.Length];
        data[0] = priorityTimeTick;
        data[1] = timeoutTicks;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2, 2), checked((ushort)embeddedCipRequest.Length));
        embeddedCipRequest.CopyTo(data.AsSpan(4));
        int routeHeaderOffset = 4 + embeddedCipRequest.Length + pad;
        data[routeHeaderOffset] = checked((byte)(routePath.Length / 2));
        data[routeHeaderOffset + 1] = 0x00;
        routePath.CopyTo(data.AsSpan(routeHeaderOffset + 2));

        return CipProtocol.BuildCipRequest(
            CipProtocol.UnconnectedSendService,
            CipProtocol.ConnectionManagerClassId,
            instanceId: 1,
            attributeId: null,
            data);
    }
}
