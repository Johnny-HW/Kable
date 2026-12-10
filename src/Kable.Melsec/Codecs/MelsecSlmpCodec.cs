namespace Kable.Melsec.Codecs;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using Kable.Codecs;
using Kable.Melsec.Protocol;

/// <summary>
/// 미쓰비시 SLMP / MC Protocol 3E 및 4E 바이너리 프레임 코덱.
/// 3E 모드는 FIFO(TryExtractCorrelationKey=false)를 유지하고, 4E 모드는 SerialNo 기반 다중화(INumericCorrelationCodec)를 지원합니다.
/// </summary>
public sealed class MelsecSlmpCodec : INumericCorrelationCodec<Slmp3EFrame>
{
    private readonly int _maxFrameSize;
    private readonly MelsecFrameType _frameType;

    public bool SupportsCorrelationId => _frameType == MelsecFrameType.Frame4E;
    public int MaxFrameSize => _maxFrameSize;

    public MelsecSlmpCodec(int maxFrameSize = 4096, MelsecFrameType frameType = MelsecFrameType.Frame3E)
    {
        if (maxFrameSize < SlmpFrameCodecHelper.AccessRoute3ELength + SlmpFrameCodecHelper.RequestCommandHeaderLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxFrameSize),
                $"MaxFrameSize must be at least {SlmpFrameCodecHelper.AccessRoute3ELength + SlmpFrameCodecHelper.RequestCommandHeaderLength} bytes.");
        }

        _maxFrameSize = maxFrameSize;
        _frameType = frameType;
    }

    public void Encode(Slmp3EFrame message, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(output);

        if (message.IsResponse)
        {
            EncodeResponse(message, output);
            return;
        }

        EncodeRequest(message, output);
    }

    public bool TryDecode(ref ReadOnlySequence<byte> buffer, out Slmp3EFrame message)
    {
        if (buffer.Length < SlmpFrameCodecHelper.AccessRoute3ELength)
        {
            message = null!;
            return false;
        }

        Span<byte> subheaderBytes = stackalloc byte[2];
        buffer.Slice(0, 2).CopyTo(subheaderBytes);
        ushort subheader = BinaryPrimitives.ReadUInt16LittleEndian(subheaderBytes);

        bool is4E = subheader is SlmpFrameCodecHelper.Request4ESubheader or SlmpFrameCodecHelper.Response4ESubheader;
        bool is3E = subheader is SlmpFrameCodecHelper.Request3ESubheader or SlmpFrameCodecHelper.Response3ESubheader;
        if (!is4E && !is3E)
        {
            buffer = buffer.Slice(1);
            message = null!;
            return false;
        }

        int headerLength = is4E ? SlmpFrameCodecHelper.AccessRoute4ELength : SlmpFrameCodecHelper.AccessRoute3ELength;
        if (buffer.Length < headerLength)
        {
            message = null!;
            return false;
        }

        Span<byte> header = stackalloc byte[SlmpFrameCodecHelper.AccessRoute4ELength];
        buffer.Slice(0, headerLength).CopyTo(header.Slice(0, headerLength));

        int offset = 2;
        ushort serialNo = 0;
        ushort reserved = 0;
        if (is4E)
        {
            serialNo = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(offset, 2));
            reserved = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(offset + 2, 2));
            offset += 4;
        }

        byte netNo = header[offset];
        byte pcNo = header[offset + 1];
        ushort destIo = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(offset + 2, 2));
        byte destStation = header[offset + 4];
        ushort lengthField = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(offset + 5, 2));

        bool isRequest = subheader is SlmpFrameCodecHelper.Request3ESubheader or SlmpFrameCodecHelper.Request4ESubheader;
        int minBody = isRequest ? SlmpFrameCodecHelper.RequestCommandHeaderLength : SlmpFrameCodecHelper.ResponseEndCodeLength;
        int totalFrameSize = headerLength + lengthField;

        if (totalFrameSize < headerLength + minBody || totalFrameSize > _maxFrameSize)
        {
            buffer = buffer.Slice(1);
            message = null!;
            return false;
        }

        if (buffer.Length < totalFrameSize)
        {
            message = null!;
            return false;
        }

        message = isRequest
            ? SlmpFrameCodecHelper.DecodeRequestBody(buffer, headerLength, subheader, serialNo, reserved, netNo, pcNo, destIo, destStation, lengthField)
            : SlmpFrameCodecHelper.DecodeResponseBody(buffer, headerLength, subheader, serialNo, reserved, netNo, pcNo, destIo, destStation, lengthField);

        buffer = buffer.Slice(buffer.GetPosition(totalFrameSize));
        return true;
    }

    public bool TryExtractCorrelationKey(Slmp3EFrame message, out ulong key)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Is4E)
        {
            key = message.SerialNo;
            return true;
        }

        key = 0;
        return false;
    }

    public string? ExtractCorrelationId(Slmp3EFrame message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return message.Is4E ? message.SerialNo.ToString("X4", CultureInfo.InvariantCulture) : null;
    }

    public bool IsAutonomousMessage(Slmp3EFrame message) => false;

    private void EncodeRequest(Slmp3EFrame message, IBufferWriter<byte> output)
    {
        int headerLength = SlmpFrameCodecHelper.GetHeaderLength(message);
        int reqDataLen = SlmpFrameCodecHelper.RequestCommandHeaderLength + message.Data.Length;
        int totalLength = headerLength + reqDataLen;
        if (reqDataLen > ushort.MaxValue || totalLength > _maxFrameSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"SLMP request length ({totalLength} bytes, data length {reqDataLen}) exceeds limit (maxFrameSize={_maxFrameSize}, max16Bit={ushort.MaxValue}).");
        }

        Span<byte> span = output.GetSpan(totalLength);
        SlmpFrameCodecHelper.WriteAccessRoute(span, message, (ushort)reqDataLen);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(headerLength, 2), message.MonitoringTimer);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(headerLength + 2, 2), message.Command);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(headerLength + 4, 2), message.Subcommand);

        if (!message.Data.IsEmpty)
        {
            message.Data.Span.CopyTo(span.Slice(headerLength + 6, message.Data.Length));
        }

        output.Advance(totalLength);
    }

    private void EncodeResponse(Slmp3EFrame message, IBufferWriter<byte> output)
    {
        int headerLength = SlmpFrameCodecHelper.GetHeaderLength(message);
        int respDataLen = SlmpFrameCodecHelper.ResponseEndCodeLength + message.Data.Length;
        int totalLength = headerLength + respDataLen;
        if (respDataLen > ushort.MaxValue || totalLength > _maxFrameSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(message),
                $"SLMP response length ({totalLength} bytes, data length {respDataLen}) exceeds limit (maxFrameSize={_maxFrameSize}, max16Bit={ushort.MaxValue}).");
        }

        Span<byte> span = output.GetSpan(totalLength);
        SlmpFrameCodecHelper.WriteAccessRoute(span, message, (ushort)respDataLen);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(headerLength, 2), message.MonitoringTimer);

        if (!message.Data.IsEmpty)
        {
            message.Data.Span.CopyTo(span.Slice(headerLength + 2, message.Data.Length));
        }

        output.Advance(totalLength);
    }
}
