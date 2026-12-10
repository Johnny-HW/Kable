namespace Kable.EtherNetIp;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kable.EtherNetIp.Protocol;

public sealed partial class EtherNetIpClient
{
    public async Task<T> ReadTagAsync<T>(string tagName, CancellationToken ct = default)
    {
        (ushort dataType, byte[] rawBytes) = await ReadTagRawAsync(tagName, elementCount: 1, ct).ConfigureAwait(false);
        return CipTagValueSerializer.Decode<T>(dataType, rawBytes);
    }

    public async Task WriteTagAsync<T>(string tagName, T value, CancellationToken ct = default)
    {
        byte[] encoded = CipTagValueSerializer.Encode(value, out ushort dataType, out ushort elementCount);
        int maxChunkBytes = Math.Max(32, _options.MaxConnectionSize - 64);

        if (encoded.Length <= maxChunkBytes)
        {
            byte[] req = CipSymbolicTagCodec.BuildWriteTagRequest(tagName, dataType, elementCount, encoded);
            await SendCipPayloadAsync(
                req,
                (byte)CipServiceCode.WriteTag,
                CipProtocol.MessageRouterClassId,
                instanceId: 0,
                allowRouteWrap: true,
                allowPartialTransfer: false,
                ct).ConfigureAwait(false);
            return;
        }

        uint offset = 0;
        while (offset < (uint)encoded.Length)
        {
            int chunkLen = Math.Min(maxChunkBytes, encoded.Length - (int)offset);
            byte[] req = CipSymbolicTagCodec.BuildWriteTagFragmentedRequest(
                tagName,
                dataType,
                elementCount,
                offset,
                encoded.AsSpan((int)offset, chunkLen));

            await SendCipPayloadAsync(
                req,
                (byte)CipServiceCode.WriteTagFragmented,
                CipProtocol.MessageRouterClassId,
                instanceId: 0,
                allowRouteWrap: true,
                allowPartialTransfer: false,
                ct).ConfigureAwait(false);

            offset += (uint)chunkLen;
        }
    }

    public async Task<IReadOnlyDictionary<string, object?>> ReadTagsAsync(
        IReadOnlyList<string> tagNames,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tagNames);
        if (tagNames.Count == 0)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        var subRequests = new ReadOnlyMemory<byte>[tagNames.Count];
        for (int i = 0; i < tagNames.Count; i++)
        {
            subRequests[i] = CipSymbolicTagCodec.BuildReadTagRequest(tagNames[i]);
        }

        byte[] multiReq = CipSymbolicTagCodec.BuildMultipleServicePacket(subRequests);
        var reply = await SendCipPayloadAsync(
            multiReq,
            (byte)CipServiceCode.MultipleServicePacket,
            CipProtocol.MessageRouterClassId,
            instanceId: 1,
            allowRouteWrap: true,
            allowPartialTransfer: false,
            ct).ConfigureAwait(false);

        var subReplies = CipSymbolicTagCodec.ParseMultipleServiceReply(reply);
        if (subReplies.Count != tagNames.Count)
        {
            throw new EtherNetIpException(
                $"MultipleServicePacket reply count ({subReplies.Count}) did not match request count ({tagNames.Count}).");
        }

        var result = new Dictionary<string, object?>(tagNames.Count, StringComparer.Ordinal);
        for (int i = 0; i < tagNames.Count; i++)
        {
            var sub = subReplies[i];
            CipProtocol.ValidateReply(sub, (byte)CipServiceCode.ReadTag, CipProtocol.MessageRouterClassId, 0);
            var raw = CipSymbolicTagCodec.ParseTagReadPayload(sub.Data.Span, out ushort dataType);
            result[tagNames[i]] = CipTagValueSerializer.DecodeDynamic(dataType, raw);
        }

        return result;
    }

    internal async Task<(ushort DataType, byte[] RawBytes)> ReadTagRawAsync(
        string tagName,
        ushort elementCount,
        CancellationToken ct)
    {
        byte[] initialReq = CipSymbolicTagCodec.BuildReadTagRequest(tagName, elementCount);
        var reply = await SendCipPayloadAsync(
            initialReq,
            (byte)CipServiceCode.ReadTag,
            CipProtocol.MessageRouterClassId,
            instanceId: 0,
            allowRouteWrap: true,
            allowPartialTransfer: true,
            ct).ConfigureAwait(false);

        var initialChunk = CipSymbolicTagCodec.ParseTagReadPayload(reply.Data.Span, out ushort dataType);
        if (reply.IsSuccess)
        {
            return (dataType, initialChunk.ToArray());
        }

        using var buffer = new MemoryStream();
        buffer.Write(initialChunk);
        uint offset = checked((uint)initialChunk.Length);

        while (reply.GeneralStatus == CipProtocol.PartialTransferStatus)
        {
            byte[] fragReq = CipSymbolicTagCodec.BuildReadTagFragmentedRequest(tagName, elementCount, offset);
            reply = await SendCipPayloadAsync(
                fragReq,
                (byte)CipServiceCode.ReadTagFragmented,
                CipProtocol.MessageRouterClassId,
                instanceId: 0,
                allowRouteWrap: true,
                allowPartialTransfer: true,
                ct).ConfigureAwait(false);

            var chunk = CipSymbolicTagCodec.ParseTagReadPayload(reply.Data.Span, out _);
            if (chunk.IsEmpty && reply.GeneralStatus == CipProtocol.PartialTransferStatus)
            {
                throw new EtherNetIpException("Fragmented tag read returned an empty partial chunk.");
            }

            buffer.Write(chunk);
            offset += checked((uint)chunk.Length);
        }

        return (dataType, buffer.ToArray());
    }
}
