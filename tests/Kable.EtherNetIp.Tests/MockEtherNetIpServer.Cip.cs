namespace Kable.EtherNetIp.Tests;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Kable.EtherNetIp.Protocol;

internal sealed partial class MockEtherNetIpServer
{
    public void SetTag(string tagName, ushort dataType, byte[] value)
        => _tags[tagName] = (dataType, (byte[])value.Clone());

    private byte[] HandleSendUnitData(ReadOnlySpan<byte> encapData)
    {
        Interlocked.Increment(ref _sendUnitDataCount);
        uint connId = 0;
        ushort seq = 0;
        ReadOnlySpan<byte> cipReq = default;

        ushort itemCount = BinaryPrimitives.ReadUInt16LittleEndian(encapData.Slice(6, 2));
        int offset = 8;
        for (int i = 0; i < itemCount; i++)
        {
            var itemType = (CipCpfItemType)BinaryPrimitives.ReadUInt16LittleEndian(encapData.Slice(offset, 2));
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(encapData.Slice(offset + 2, 2));
            offset += 4;
            var item = encapData.Slice(offset, len);
            if (itemType == CipCpfItemType.ConnectedAddress)
            {
                connId = BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(0, 4));
            }
            else if (itemType == CipCpfItemType.ConnectedData)
            {
                seq = BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(0, 2));
                cipReq = item.Slice(2);
            }
            offset += len;
        }

        byte[] cipReply = HandleCipRequest(cipReq);
        return CipConnectionManager.BuildSendUnitDataPayload(connId, seq, cipReply);
    }

    private bool TryHandleAdvancedCip(
        byte service,
        ushort classId,
        ushort instanceId,
        ReadOnlySpan<byte> data,
        out byte[] reply)
    {
        if (classId == CipProtocol.MessageRouterClassId && instanceId == 1 && service == (byte)CipServiceCode.MultipleServicePacket)
        {
            reply = HandleMultipleService(data);
            return true;
        }

        if (classId == CipProtocol.ConnectionManagerClassId && instanceId == 1)
        {
            if (service == CipProtocol.UnconnectedSendService)
            {
                Interlocked.Increment(ref _unconnectedSendCount);
                ushort embeddedLen = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2));
                reply = HandleCipRequest(data.Slice(4, embeddedLen));
                return true;
            }

            if (service is (byte)CipServiceCode.ForwardOpen or (byte)CipServiceCode.LargeForwardOpen)
            {
                if (service == (byte)CipServiceCode.LargeForwardOpen)
                {
                    Interlocked.Increment(ref _largeForwardOpenCount);
                }
                else
                {
                    Interlocked.Increment(ref _forwardOpenCount);
                }

                uint oToT = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(2, 4));
                uint tToO = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(6, 4));
                ushort serial = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(10, 2));
                ushort vendor = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(12, 2));
                uint origSerial = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(14, 4));
                uint rpi = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(22, 4));

                byte[] openReply = new byte[26];
                BinaryPrimitives.WriteUInt32LittleEndian(openReply.AsSpan(0, 4), oToT);
                BinaryPrimitives.WriteUInt32LittleEndian(openReply.AsSpan(4, 4), tToO);
                BinaryPrimitives.WriteUInt16LittleEndian(openReply.AsSpan(8, 2), serial);
                BinaryPrimitives.WriteUInt16LittleEndian(openReply.AsSpan(10, 2), vendor);
                BinaryPrimitives.WriteUInt32LittleEndian(openReply.AsSpan(12, 4), origSerial);
                BinaryPrimitives.WriteUInt32LittleEndian(openReply.AsSpan(16, 4), rpi);
                BinaryPrimitives.WriteUInt32LittleEndian(openReply.AsSpan(20, 4), rpi);
                reply = BuildCipSuccess(service, openReply);
                return true;
            }

            if (service == (byte)CipServiceCode.ForwardClose)
            {
                Interlocked.Increment(ref _forwardCloseCount);
                reply = BuildCipSuccess(service, new byte[10]);
                return true;
            }
        }

        reply = Array.Empty<byte>();
        return false;
    }

    private byte[] HandleMultipleService(ReadOnlySpan<byte> data)
    {
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2));
        var subReplies = new List<byte[]>(count);
        for (int i = 0; i < count; i++)
        {
            int start = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2 + (i * 2), 2));
            int end = i + 1 < count ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2 + ((i + 1) * 2), 2)) : data.Length;
            subReplies.Add(HandleCipRequest(data.Slice(start, end - start)));
        }

        int tableSize = 2 + (count * 2);
        int totalLen = tableSize;
        foreach (var sr in subReplies)
        {
            totalLen += sr.Length;
        }

        byte[] outData = new byte[totalLen];
        BinaryPrimitives.WriteUInt16LittleEndian(outData.AsSpan(0, 2), count);
        int offset = tableSize;
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(outData.AsSpan(2 + (i * 2), 2), (ushort)offset);
            subReplies[i].CopyTo(outData.AsSpan(offset));
            offset += subReplies[i].Length;
        }

        return BuildCipSuccess((byte)CipServiceCode.MultipleServicePacket, outData);
    }

    private byte[] HandleSymbolicTagCip(byte service, ReadOnlySpan<byte> epath, ReadOnlySpan<byte> data)
    {
        string tagKey = DecodeTagKey(epath);

        switch (service)
        {
            case (byte)CipServiceCode.ReadTag:
                if (!_tags.TryGetValue(tagKey, out var entry))
                {
                    return BuildCipError(service, 0x05, []);
                }

                if (entry.Value.Length <= MaxTagFragmentBytes)
                {
                    return BuildTagDataReply(service, 0x00, entry.DataType, entry.Value);
                }

                return BuildTagDataReply(service, CipProtocol.PartialTransferStatus, entry.DataType, entry.Value.AsSpan(0, MaxTagFragmentBytes));

            case (byte)CipServiceCode.ReadTagFragmented:
                Interlocked.Increment(ref _fragmentedReadCount);
                if (!_tags.TryGetValue(tagKey, out var fragEntry))
                {
                    return BuildCipError(service, 0x05, []);
                }

                uint readOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(2, 4));
                if (readOffset >= (uint)fragEntry.Value.Length)
                {
                    return BuildTagDataReply(service, 0x00, fragEntry.DataType, ReadOnlySpan<byte>.Empty);
                }

                int remaining = fragEntry.Value.Length - (int)readOffset;
                int chunk = Math.Min(MaxTagFragmentBytes, remaining);
                byte status = (int)readOffset + chunk < fragEntry.Value.Length ? CipProtocol.PartialTransferStatus : (byte)0x00;
                return BuildTagDataReply(service, status, fragEntry.DataType, fragEntry.Value.AsSpan((int)readOffset, chunk));

            case (byte)CipServiceCode.WriteTag:
                ushort writeType = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2));
                _tags[tagKey] = (writeType, data.Slice(4).ToArray());
                return BuildCipSuccess(service, []);

            case (byte)CipServiceCode.WriteTagFragmented:
                Interlocked.Increment(ref _fragmentedWriteCount);
                ushort fType = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2));
                uint writeOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
                var writeChunk = data.Slice(8);
                byte[] existing = writeOffset == 0 || !_tags.TryGetValue(tagKey, out var cur) ? [] : cur.Value;
                byte[] combined = new byte[Math.Max(existing.Length, (int)writeOffset + writeChunk.Length)];
                existing.CopyTo(combined.AsSpan());
                writeChunk.CopyTo(combined.AsSpan((int)writeOffset));
                _tags[tagKey] = (fType, combined);
                return BuildCipSuccess(service, []);

            default:
                return BuildCipError(service, 0x08, []);
        }
    }

    private static byte[] BuildTagDataReply(byte service, byte status, ushort dataType, ReadOnlySpan<byte> valueBytes)
    {
        byte[] reply = new byte[4 + 2 + valueBytes.Length];
        reply[0] = (byte)(service | 0x80);
        reply[2] = status;
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(4, 2), dataType);
        valueBytes.CopyTo(reply.AsSpan(6));
        return reply;
    }

    private static string DecodeTagKey(ReadOnlySpan<byte> epath)
    {
        var sb = new StringBuilder();
        int idx = 0;
        while (idx < epath.Length)
        {
            byte seg = epath[idx];
            if (seg == CipSymbolicTagCodec.SegmentExtendedSymbol)
            {
                byte len = epath[idx + 1];
                if (sb.Length > 0) sb.Append('.');
                sb.Append(Encoding.ASCII.GetString(epath.Slice(idx + 2, len)));
                idx += 2 + len + (len & 1);
            }
            else if (seg == CipSymbolicTagCodec.SegmentMember8Bit)
            {
                sb.Append('[').Append(epath[idx + 1]).Append(']');
                idx += 2;
            }
            else if (seg == CipSymbolicTagCodec.SegmentMember16Bit)
            {
                ushort v = BinaryPrimitives.ReadUInt16LittleEndian(epath.Slice(idx + 2, 2));
                sb.Append('[').Append(v).Append(']');
                idx += 4;
            }
            else if (seg == CipSymbolicTagCodec.SegmentMember32Bit)
            {
                uint v = BinaryPrimitives.ReadUInt32LittleEndian(epath.Slice(idx + 2, 4));
                sb.Append('[').Append(v).Append(']');
                idx += 6;
            }
            else
            {
                break;
            }
        }
        return sb.ToString();
    }
}
