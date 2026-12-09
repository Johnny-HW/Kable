namespace Kable.EtherNetIp.Tests;

using System;
using System.Buffers;
using Kable.EtherNetIp.Codecs;
using Kable.EtherNetIp.Protocol;
using Kable.Exceptions;
using Xunit;

public sealed class EtherNetIpCodecTests
{
    [Fact]
    public void EncodeAndDecode_RoundTripsHeaderAndPayload()
    {
        var codec = new EtherNetIpCodec();
        var writer = new ArrayBufferWriter<byte>();
        var frame = EipFrame.CreateRegisterSession(senderContext: 0x01020304_05060708UL);

        codec.Encode(frame, writer);
        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);

        Assert.Equal(28, seq.Length);
        Assert.True(codec.TryDecode(ref seq, out var decoded));
        Assert.Equal(0, seq.Length);
        Assert.Equal(EipCommand.RegisterSession, decoded.Header.Command);
        Assert.Equal((ushort)4, decoded.Header.Length);
        Assert.Equal(0x01020304_05060708UL, decoded.Header.SenderContext);
        Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x00 }, decoded.Payload.ToArray());
        Assert.Equal("0102030405060708", codec.ExtractCorrelationId(decoded));
        Assert.IsAssignableFrom<Kable.Codecs.INumericCorrelationCodec<EipFrame>>(codec);
        Assert.True(codec.TryExtractCorrelationKey(decoded, out ulong key));
        Assert.Equal(0x01020304_05060708UL, key);
    }

    [Fact]
    public void TryDecode_PartialHeaderAndPartialPayload_ReturnsFalseWithoutConsuming()
    {
        var codec = new EtherNetIpCodec();
        var writer = new ArrayBufferWriter<byte>();
        var frame = EipFrame.CreateSendRRData(0x11223344, new byte[] { 10, 20, 30, 40 }, senderContext: 42);
        codec.Encode(frame, writer);

        byte[] full = writer.WrittenSpan.ToArray();

        // Partial header (< 24 bytes)
        var partialHeader = new ReadOnlySequence<byte>(full.AsMemory(0, 12));
        Assert.False(codec.TryDecode(ref partialHeader, out _));
        Assert.Equal(12, partialHeader.Length);

        // Full header but partial payload
        var partialPayload = new ReadOnlySequence<byte>(full.AsMemory(0, 26));
        Assert.False(codec.TryDecode(ref partialPayload, out _));
        Assert.Equal(26, partialPayload.Length);

        // Complete frame
        var complete = new ReadOnlySequence<byte>(full);
        Assert.True(codec.TryDecode(ref complete, out var decoded));
        Assert.Equal(0, complete.Length);
        Assert.Equal(0x11223344u, decoded.Header.SessionHandle);
        Assert.Equal(new byte[] { 10, 20, 30, 40 }, decoded.Payload.ToArray());
    }

    [Fact]
    public void TryDecode_ExceedingMaxFrameSize_ThrowsProtocolViolationException()
    {
        var codec = new EtherNetIpCodec(maxFrameSize: 64);
        var writer = new ArrayBufferWriter<byte>();
        var oversized = EipFrame.CreateNop(new byte[100]);

        Assert.Throws<ArgumentOutOfRangeException>(() => codec.Encode(oversized, writer));

        var wireCodec = new EtherNetIpCodec();
        wireCodec.Encode(oversized, writer);
        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);

        Assert.Throws<ProtocolViolationException>(() => codec.TryDecode(ref seq, out _));
    }

    [Fact]
    public void CipProtocol_BuildEpath_Encodes8BitAnd16BitLogicalSegments()
    {
        byte[] epath8 = CipProtocol.BuildEpath(0x04, 150, 0x03);
        Assert.Equal(new byte[] { 0x20, 0x04, 0x24, 150, 0x30, 0x03 }, epath8);

        byte[] epath16 = CipProtocol.BuildEpath(0x0102, 0x0304, 0x0506);
        Assert.Equal(new byte[]
        {
            0x21, 0x00, 0x02, 0x01,
            0x25, 0x00, 0x04, 0x03,
            0x31, 0x00, 0x06, 0x05
        }, epath16);
    }

    [Fact]
    public void CipCpfReader_TruncatedOrMissingItems_ThrowEtherNetIpException()
    {
        // Truncated CPF item header in ListIdentity (itemCount=1, only 2 header bytes follow)
        byte[] truncatedListHeader = [0x01, 0x00, 0x0C, 0x00];
        Assert.Throws<EtherNetIpException>(() => CipIdentityParser.ParseListIdentityPayload(truncatedListHeader));

        // Truncated CPF item payload in SendRRData (itemCount=1, length=10, only 2 bytes follow)
        byte[] truncatedSendPayload = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0xB2, 0x00, 0x0A, 0x00, 0x01, 0x02];
        Assert.Throws<EtherNetIpException>(() => CipProtocol.ParseSendRRDataReply(truncatedSendPayload));

        // Valid NullAddress item only, missing UnconnectedData/ConnectedData item
        byte[] missingDataItem = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.Throws<EtherNetIpException>(() => CipProtocol.ParseSendRRDataReply(missingDataItem));
    }
}
