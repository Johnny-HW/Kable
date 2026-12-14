namespace Kable.EtherNetIp.Tests;

using System;
using System.Buffers;
using Common.Testing.Traits;
using Kable.EtherNetIp.Codecs;
using Kable.EtherNetIp.Protocol;
using Kable.Exceptions;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class EtherNetIpCodecTests
{
    [Fact]
    public void EncodeAndDecode_RegisterSession_RoundTripsHeaderAndPayload()
    {
        var codec = new EtherNetIpCodec();
        var writer = new ArrayBufferWriter<byte>();
        var frame = EipFrame.CreateRegisterSession(senderContext: 0x01020304_05060708UL);

        codec.Encode(frame, writer);
        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);

        seq.Length.ShouldBe(28);
        codec.TryDecode(ref seq, out var decoded).ShouldBeTrue();
        seq.Length.ShouldBe(0);
        decoded.Header.Command.ShouldBe(EipCommand.RegisterSession);
        decoded.Header.Length.ShouldBe((ushort)4);
        decoded.Header.SenderContext.ShouldBe(0x01020304_05060708UL);
        decoded.Payload.ToArray().ShouldBe(new byte[] { 0x01, 0x00, 0x00, 0x00 });
        codec.ExtractCorrelationId(decoded).ShouldBe("0102030405060708");
        codec.ShouldBeAssignableTo<Kable.Codecs.INumericCorrelationCodec<EipFrame>>();
        codec.TryExtractCorrelationKey(decoded, out ulong key).ShouldBeTrue();
        key.ShouldBe(0x01020304_05060708UL);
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
        codec.TryDecode(ref partialHeader, out _).ShouldBeFalse();
        partialHeader.Length.ShouldBe(12);

        // Full header but partial payload
        var partialPayload = new ReadOnlySequence<byte>(full.AsMemory(0, 26));
        codec.TryDecode(ref partialPayload, out _).ShouldBeFalse();
        partialPayload.Length.ShouldBe(26);

        // Complete frame
        var complete = new ReadOnlySequence<byte>(full);
        codec.TryDecode(ref complete, out var decoded).ShouldBeTrue();
        complete.Length.ShouldBe(0);
        decoded.Header.SessionHandle.ShouldBe(0x11223344u);
        decoded.Payload.ToArray().ShouldBe(new byte[] { 10, 20, 30, 40 });
    }

    [Fact]
    public void TryDecode_ExceedingMaxFrameSize_ThrowsProtocolViolationException()
    {
        var codec = new EtherNetIpCodec(maxFrameSize: 64);
        var writer = new ArrayBufferWriter<byte>();
        var oversized = EipFrame.CreateNop(new byte[100]);

        Should.Throw<ArgumentOutOfRangeException>(() => codec.Encode(oversized, writer));

        var wireCodec = new EtherNetIpCodec();
        wireCodec.Encode(oversized, writer);
        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);

        Should.Throw<ProtocolViolationException>(() => codec.TryDecode(ref seq, out _));
    }

    [Fact]
    public void CipProtocol_BuildEpath_Encodes8BitAnd16BitLogicalSegments()
    {
        byte[] epath8 = CipProtocol.BuildEpath(0x04, 150, 0x03);
        epath8.ShouldBe(new byte[] { 0x20, 0x04, 0x24, 150, 0x30, 0x03 });

        byte[] epath16 = CipProtocol.BuildEpath(0x0102, 0x0304, 0x0506);
        epath16.ShouldBe(new byte[]
        {
            0x21, 0x00, 0x02, 0x01,
            0x25, 0x00, 0x04, 0x03,
            0x31, 0x00, 0x06, 0x05
        });
    }

    [Fact]
    public void CipCpfReader_TruncatedOrMissingItems_ThrowEtherNetIpException()
    {
        // Truncated CPF item header in ListIdentity (itemCount=1, only 2 header bytes follow)
        byte[] truncatedListHeader = [0x01, 0x00, 0x0C, 0x00];
        Should.Throw<EtherNetIpException>(() => CipIdentityParser.ParseListIdentityPayload(truncatedListHeader));

        // Truncated CPF item payload in SendRRData (itemCount=1, length=10, only 2 bytes follow)
        byte[] truncatedSendPayload = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0xB2, 0x00, 0x0A, 0x00, 0x01, 0x02];
        Should.Throw<EtherNetIpException>(() => CipProtocol.ParseSendRRDataReply(truncatedSendPayload));

        // Valid NullAddress item only, missing UnconnectedData/ConnectedData item
        byte[] missingDataItem = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00];
        Should.Throw<EtherNetIpException>(() => CipProtocol.ParseSendRRDataReply(missingDataItem));
    }
}
