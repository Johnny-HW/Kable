namespace Kable.Hsms.Protocol;

using System;
using Kable.Hsms.Secs2;

/// <summary>
/// Represents a decoded or outbound SEMI E37 HSMS message (10-byte header + optional SECS-II body).
/// </summary>
public sealed record HsmsMessage(HsmsHeader Header, ReadOnlyMemory<byte> Body)
{
    public HsmsMessage(HsmsHeader header) : this(header, ReadOnlyMemory<byte>.Empty) { }

    /// <summary>Gets whether this message carries a SECS-II body payload.</summary>
    public bool HasBody => !Body.IsEmpty;

    /// <summary>Decodes the SECS-II body item, or returns <see langword="null"/> if the body is empty.</summary>
    public SecsItem? DecodeBody(int maxDepth = Secs2Decoder.DefaultMaxDepth)
        => Body.IsEmpty ? null : Secs2Decoder.Decode(Body, maxDepth);

    public static HsmsMessage CreateData(
        ushort sessionId,
        byte stream,
        byte function,
        bool replyExpected,
        uint systemBytes,
        SecsItem? body = null)
    {
        var header = HsmsHeader.CreateData(sessionId, stream, function, replyExpected, systemBytes);
        ReadOnlyMemory<byte> payload = body == null
            ? ReadOnlyMemory<byte>.Empty
            : Secs2Encoder.Encode(body);
        return new HsmsMessage(header, payload);
    }

    public static HsmsMessage CreateData(
        ushort sessionId,
        byte stream,
        byte function,
        bool replyExpected,
        uint systemBytes,
        ReadOnlyMemory<byte> rawBody)
    {
        var header = HsmsHeader.CreateData(sessionId, stream, function, replyExpected, systemBytes);
        return new HsmsMessage(header, rawBody);
    }

    public static HsmsMessage CreateSelectRequest(uint systemBytes, ushort sessionId = HsmsHeader.ControlSessionId)
        => new(HsmsHeader.CreateControl(HsmsSType.SelectReq, systemBytes, sessionId));

    public static HsmsMessage CreateSelectResponse(uint systemBytes, byte selectStatus = 0, ushort sessionId = HsmsHeader.ControlSessionId)
        => new(HsmsHeader.CreateControl(HsmsSType.SelectRsp, systemBytes, sessionId, headerByte3: selectStatus));

    public static HsmsMessage CreateDeselectRequest(uint systemBytes, ushort sessionId = HsmsHeader.ControlSessionId)
        => new(HsmsHeader.CreateControl(HsmsSType.DeselectReq, systemBytes, sessionId));

    public static HsmsMessage CreateDeselectResponse(uint systemBytes, byte deselectStatus = 0, ushort sessionId = HsmsHeader.ControlSessionId)
        => new(HsmsHeader.CreateControl(HsmsSType.DeselectRsp, systemBytes, sessionId, headerByte3: deselectStatus));

    public static HsmsMessage CreateLinktestRequest(uint systemBytes, ushort sessionId = HsmsHeader.ControlSessionId)
        => new(HsmsHeader.CreateControl(HsmsSType.LinktestReq, systemBytes, sessionId));

    public static HsmsMessage CreateLinktestResponse(uint systemBytes, ushort sessionId = HsmsHeader.ControlSessionId)
        => new(HsmsHeader.CreateControl(HsmsSType.LinktestRsp, systemBytes, sessionId));

    public static HsmsMessage CreateSeparateRequest(uint systemBytes, ushort sessionId = HsmsHeader.ControlSessionId)
        => new(HsmsHeader.CreateControl(HsmsSType.SeparateReq, systemBytes, sessionId));

    public static HsmsMessage CreateRejectRequest(byte headerByte2, byte reasonCode, uint systemBytes, ushort sessionId = HsmsHeader.ControlSessionId)
        => new(HsmsHeader.CreateControl(HsmsSType.RejectReq, systemBytes, sessionId, headerByte2, reasonCode));

    public static HsmsMessage CreateS9Error(ushort sessionId, byte s9Function, HsmsHeader offendingHeader, uint systemBytes)
    {
        byte[] headerBytes = new byte[HsmsHeader.HeaderSize];
        offendingHeader.WriteTo(headerBytes);
        return CreateData(sessionId, stream: 9, function: s9Function, replyExpected: false, systemBytes, SecsItem.B(headerBytes));
    }

    public override string ToString()
    {
        if (Header.SType == HsmsSType.DataMessage)
        {
            string w = Header.WBit ? " W" : string.Empty;
            return $"S{Header.Stream}F{Header.Function}{w} [{Header.SystemBytes:X8}]";
        }

        return $"{Header.SType} [{Header.SystemBytes:X8}]";
    }
}
