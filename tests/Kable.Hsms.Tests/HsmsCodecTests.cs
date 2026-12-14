namespace Kable.Hsms.Tests;

using System;
using System.Buffers;
using System.Buffers.Binary;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class HsmsCodecTests
{
    [Fact]
    public void EncodeAndTryDecode_FragmentedBuffer_ReassemblesCompleteMessages()
    {
        var codec = new HsmsCodec();
        var msg1 = HsmsMessage.CreateData(1, 1, 1, replyExpected: true, systemBytes: 0x0000_0042, SecsItem.A("HELLO"));
        var msg2 = HsmsMessage.CreateLinktestRequest(0xDEAD_BEEF);

        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(msg1, writer);
        codec.Encode(msg2, writer);
        byte[] wire = writer.WrittenSpan.ToArray();

        // Split into fragmented 3-byte ReadOnlySequence segments
        var seq = BuildFragmentedSequence(wire, chunkSize: 3);

        // Partial prefix must return false without losing data
        var partial = seq.Slice(0, 8);
        codec.TryDecode(ref partial, out _).ShouldBeFalse();

        codec.TryDecode(ref seq, out var decoded1).ShouldBeTrue();
        decoded1.Header.SessionId.ShouldBe((ushort)1);
        decoded1.Header.Stream.ShouldBe((byte)1);
        decoded1.Header.Function.ShouldBe((byte)1);
        decoded1.Header.WBit.ShouldBeTrue();
        decoded1.Header.SystemBytes.ShouldBe(0x0000_0042u);
        decoded1.DecodeBody()!.GetString().ShouldBe("HELLO");

        codec.TryDecode(ref seq, out var decoded2).ShouldBeTrue();
        decoded2.Header.SType.ShouldBe(HsmsSType.LinktestReq);
        decoded2.Header.SystemBytes.ShouldBe(0xDEAD_BEEFu);
        seq.Length.ShouldBe(0);
    }

    [Fact]
    public void ExtractCorrelationId_DataMessage_ReturnsEightCharUppercaseHex()
    {
        var codec = new HsmsCodec();
        codec.SupportsCorrelationId.ShouldBeTrue();

        var msg = HsmsMessage.CreateData(0, 6, 11, true, 0x00AB_12EF);
        codec.ExtractCorrelationId(msg).ShouldBe("00AB12EF");
        codec.ShouldBeAssignableTo<Kable.Codecs.INumericCorrelationCodec<HsmsMessage>>();
        codec.TryExtractCorrelationKey(msg, out ulong key).ShouldBeTrue();
        key.ShouldBe(0x00AB_12EFUL);
    }

    [Theory]
    [InlineData(HsmsSType.DataMessage, 1, true)]
    [InlineData(HsmsSType.DataMessage, 5, true)]
    [InlineData(HsmsSType.DataMessage, 11, true)]
    [InlineData(HsmsSType.DataMessage, 0, false)]
    [InlineData(HsmsSType.DataMessage, 2, false)]
    [InlineData(HsmsSType.DataMessage, 12, false)]
    [InlineData(HsmsSType.SelectReq, 0, true)]
    [InlineData(HsmsSType.DeselectReq, 0, true)]
    [InlineData(HsmsSType.LinktestReq, 0, true)]
    [InlineData(HsmsSType.SeparateReq, 0, true)]
    [InlineData(HsmsSType.SelectRsp, 0, false)]
    [InlineData(HsmsSType.DeselectRsp, 0, false)]
    [InlineData(HsmsSType.LinktestRsp, 0, false)]
    [InlineData(HsmsSType.RejectReq, 0, false)]
    public void IsAutonomousMessage_VariousSTypes_ClassifiesPrimaryControlAndReplies(HsmsSType sType, byte function, bool expected)
    {
        var codec = new HsmsCodec();
        var header = sType == HsmsSType.DataMessage
            ? HsmsHeader.CreateData(1, 6, function, replyExpected: true, systemBytes: 1)
            : HsmsHeader.CreateControl(sType, systemBytes: 1);

        codec.IsAutonomousMessage(new HsmsMessage(header)).ShouldBe(expected);
    }

    [Fact]
    public void TryDecode_InvalidLengthPrefix_ThrowsProtocolViolation()
    {
        var codec = new HsmsCodec(maxMessageSize: 1024);

        byte[] tooSmall = new byte[14];
        BinaryPrimitives.WriteUInt32BigEndian(tooSmall, 9);
        Should.Throw<ProtocolViolationException>(() =>
        {
            var seqSmall = new ReadOnlySequence<byte>(tooSmall);
            codec.TryDecode(ref seqSmall, out _);
        });

        byte[] tooLarge = new byte[14];
        BinaryPrimitives.WriteUInt32BigEndian(tooLarge, 1025);
        Should.Throw<ProtocolViolationException>(() =>
        {
            var seqLarge = new ReadOnlySequence<byte>(tooLarge);
            codec.TryDecode(ref seqLarge, out _);
        });
    }

    [Fact]
    public void TryDecode_PartialFrameStallsPastT8_ThrowsProtocolViolation()
    {
        var clock = TestClock.Create();
        var codec = new HsmsCodec(
            maxMessageSize: HsmsCodec.DefaultMaxMessageSize,
            t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(5),
            timeProvider: clock);

        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(HsmsMessage.CreateData(1, 1, 1, true, 0x10, SecsItem.A("T8-PAYLOAD")), writer);
        byte[] wire = writer.WrittenSpan.ToArray();

        // First partial chunk arrives at t=0
        var chunk1 = new ReadOnlySequence<byte>(wire.AsMemory(0, 12));
        codec.TryDecode(ref chunk1, out _).ShouldBeFalse();

        // Advance within T8 and supply more bytes -> resets intercharacter clock, still partial
        clock.Advance(TimeSpan.FromSeconds(4));
        var chunk2 = new ReadOnlySequence<byte>(wire.AsMemory(0, 16));
        codec.TryDecode(ref chunk2, out _).ShouldBeFalse();

        // Advance >= T8 -> throws ProtocolViolationException
        clock.Advance(TimeSpan.FromSeconds(5));
        Should.Throw<ProtocolViolationException>(() =>
        {
            var stalled = new ReadOnlySequence<byte>(wire.AsMemory(0, 16));
            codec.TryDecode(ref stalled, out _);
        });

        // Subsequent complete frame decodes cleanly after timeout reset
        var full = new ReadOnlySequence<byte>(wire);
        codec.TryDecode(ref full, out var decoded).ShouldBeTrue();
        decoded.DecodeBody()!.GetString().ShouldBe("T8-PAYLOAD");
    }

    private static ReadOnlySequence<byte> BuildFragmentedSequence(byte[] data, int chunkSize)
    {
        var first = new MemorySegment(data.AsMemory(0, Math.Min(chunkSize, data.Length)));
        var current = first;
        for (int offset = chunkSize; offset < data.Length; offset += chunkSize)
        {
            current = current.Append(data.AsMemory(offset, Math.Min(chunkSize, data.Length - offset)));
        }

        return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
    }

    private sealed class MemorySegment : ReadOnlySequenceSegment<byte>
    {
        public MemorySegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public MemorySegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new MemorySegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
