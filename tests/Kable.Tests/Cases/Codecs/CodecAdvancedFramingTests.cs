namespace Kable.Tests.Cases;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Kable.Codecs;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class CodecAdvancedFramingTests
{
    private sealed class CustomBufferSegment : ReadOnlySequenceSegment<byte>
    {
        public CustomBufferSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public CustomBufferSegment SetNext(CustomBufferSegment next)
        {
            Next = next;
            next.RunningIndex = RunningIndex + Memory.Length;
            return next;
        }
    }

    private static ReadOnlySequence<byte> CreateMultiSegmentSequence(params string[] parts)
    {
        if (parts.Length == 0) return ReadOnlySequence<byte>.Empty;

        var first = new CustomBufferSegment(Encoding.UTF8.GetBytes(parts[0]));
        var current = first;

        for (int i = 1; i < parts.Length; i++)
        {
            var next = new CustomBufferSegment(Encoding.UTF8.GetBytes(parts[i]));
            current = current.SetNext(next);
        }

        return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
    }

    public static IEnumerable<object[]> SingleFrameMultiSegmentCases()
    {
        yield return [new[] { "COMMAND_PART1_", "PART2_", "PART3\n" }, "COMMAND_PART1_PART2_PART3"];
        yield return [new[] { "SEGMENT1_", "SEGMENT2_", "SEGMENT3\n" }, "SEGMENT1_SEGMENT2_SEGMENT3"];
        yield return
        [
            "STATUS_REPORT_SAMPLE_123_OK\n".Select(c => c.ToString()).ToArray(),
            "STATUS_REPORT_SAMPLE_123_OK"
        ];
        string largeString = new string('X', 8192) + "_END";
        yield return
        [
            new[]
            {
                largeString.Substring(0, 3000),
                largeString.Substring(3000, 3000),
                largeString.Substring(6000) + "\n"
            },
            largeString
        ];
    }

    [Theory]
    [MemberData(nameof(SingleFrameMultiSegmentCases))]
    public void MultiSegmentSequence_DecodesSingleMessageAndConsumesAllBytes(string[] parts, string expected)
    {
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        var sequence = CreateMultiSegmentSequence(parts);

        sequence.IsSingleSegment.ShouldBeFalse();

        bool success = codec.TryDecode(ref sequence, out var message);

        success.ShouldBeTrue();
        message.ShouldBe(expected);
        sequence.Length.ShouldBe(0);
    }

    [Theory]
    [InlineData("Data_€_Sample_Café", new[] { 4 })]
    [InlineData("Test_Résultat_OK", new[] { 1, 2 })]
    public void Utf8MultibyteSplitAcrossSegments_DecodesWithoutLoss(string expected, int[] splitSizes)
    {
        var codec = new AsciiLineCodec(delimiter: 0x0A, encoding: Encoding.UTF8);
        byte[] utf8Bytes = Encoding.UTF8.GetBytes(expected + "\n");

        int offset = 0;
        var first = new CustomBufferSegment(utf8Bytes.AsMemory(offset, splitSizes[0]));
        offset += splitSizes[0];
        var current = first;

        for (int i = 1; i < splitSizes.Length; i++)
        {
            var next = new CustomBufferSegment(utf8Bytes.AsMemory(offset, splitSizes[i]));
            offset += splitSizes[i];
            current = current.SetNext(next);
        }

        var tail = new CustomBufferSegment(utf8Bytes.AsMemory(offset, utf8Bytes.Length - offset));
        current = current.SetNext(tail);

        var sequence = new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
        bool success = codec.TryDecode(ref sequence, out var message);

        success.ShouldBeTrue();
        message.ShouldBe(expected);
        sequence.Length.ShouldBe(0);
    }

    public static IEnumerable<object[]> MultiFrameDelimiterCases()
    {
        yield return [new[] { "FIRST_PAYLOAD\r", "\nSECOND_PAYLOAD\r\n" }, new[] { "FIRST_PAYLOAD", "SECOND_PAYLOAD" }];
        yield return [new[] { "\n", "\r\n", "VALID_LINE\n" }, new[] { string.Empty, string.Empty, "VALID_LINE" }];
        yield return [new[] { "\r\n\r\n\n\nFINAL\n" }, new[] { string.Empty, string.Empty, string.Empty, string.Empty, "FINAL" }];
    }

    [Theory]
    [MemberData(nameof(MultiFrameDelimiterCases))]
    public void MultiFrameSequences_DecodeAllExpectedFrames(string[] parts, string[] expectedMessages)
    {
        var codec = new AsciiLineCodec(delimiter: 0x0A);
        var sequence = CreateMultiSegmentSequence(parts);

        foreach (string expected in expectedMessages)
        {
            codec.TryDecode(ref sequence, out var actual).ShouldBeTrue();
            actual.ShouldBe(expected);
        }

        sequence.Length.ShouldBe(0);
    }

    [Theory]
    [InlineData("$CRITICAL_ALARM_OVERTEMP", true)]
    [InlineData("#TELEMETRY_DATA_500", true)]
    [InlineData("@USER_MSG", false)]
    [InlineData("NORMAL_RESPONSE_OK", false)]
    public void TC_COD_05_CustomAlarmPrefix_CorrectlyIdentified(string message, bool expectedAutonomous)
    {
        var codec = new AsciiLineCodec();
        codec.IsAutonomousMessage(message).ShouldBe(expectedAutonomous);
    }

    [Fact]
    public void TC_COD_101_Codec_InfiniteStreamWithoutDelimiter_ThrowsProtocolViolationException()
    {
        var codec = new AsciiLineCodec(delimiter: 0x0A, maxFrameSize: 1024);
        string chunk = new string('A', 512);
        var sequence = CreateMultiSegmentSequence(chunk, chunk, "OVERFLOW");

        sequence.Length.ShouldBeGreaterThan(1024);

        Action act = () => codec.TryDecode(ref sequence, out _);
        var ex = Should.Throw<Kable.Exceptions.ProtocolViolationException>(act);
        ex.Message.ShouldContain("Frame size limit exceeded");
    }

    private sealed class BinaryLengthPrefixedCodec : IProtocolCodec<byte[]>
    {
        public bool SupportsCorrelationId => false;
        public bool IsAutonomousMessage(byte[] message) => false;
        public string? ExtractCorrelationId(byte[] message) => null;

        public void Encode(byte[] message, IBufferWriter<byte> output)
        {
            var span = output.GetSpan(4 + message.Length);
            BitConverter.GetBytes(message.Length).CopyTo(span);
            message.CopyTo(span.Slice(4));
            output.Advance(4 + message.Length);
        }

        public bool TryDecode(ref ReadOnlySequence<byte> buffer, out byte[] message)
        {
            if (buffer.Length < 4)
            {
                message = Array.Empty<byte>();
                return false;
            }

            Span<byte> lengthBytes = stackalloc byte[4];
            buffer.Slice(0, 4).CopyTo(lengthBytes);
            int bodyLen = BitConverter.ToInt32(lengthBytes);

            if (buffer.Length < 4 + bodyLen)
            {
                message = Array.Empty<byte>();
                return false;
            }

            var bodySeq = buffer.Slice(4, bodyLen);
            message = bodySeq.ToArray();
            buffer = buffer.Slice(buffer.GetPosition(4 + bodyLen));
            return true;
        }
    }

    [Fact]
    public void TC_COD_106_Codec_BinaryLengthPrefixedHeader_WaitsForFullBody()
    {
        var codec = new BinaryLengthPrefixedCodec();
        byte[] payload = Encoding.UTF8.GetBytes("BINARY_PAYLOAD_1234");
        byte[] fullPacket = new byte[4 + payload.Length];
        BitConverter.GetBytes(payload.Length).CopyTo(fullPacket, 0);
        payload.CopyTo(fullPacket, 4);

        // Header only (4 bytes)
        var seqHeaderOnly = new ReadOnlySequence<byte>(fullPacket.AsMemory(0, 4));
        codec.TryDecode(ref seqHeaderOnly, out var msg1).ShouldBeFalse();
        seqHeaderOnly.Length.ShouldBe(4);

        // Partial body (4 + 5 bytes)
        var seqPartial = new ReadOnlySequence<byte>(fullPacket.AsMemory(0, 9));
        codec.TryDecode(ref seqPartial, out var msg2).ShouldBeFalse();
        seqPartial.Length.ShouldBe(9);

        // Complete packet
        var seqComplete = new ReadOnlySequence<byte>(fullPacket);
        codec.TryDecode(ref seqComplete, out var msg3).ShouldBeTrue();
        Encoding.UTF8.GetString(msg3).ShouldBe("BINARY_PAYLOAD_1234");
        seqComplete.Length.ShouldBe(0);
    }
}

