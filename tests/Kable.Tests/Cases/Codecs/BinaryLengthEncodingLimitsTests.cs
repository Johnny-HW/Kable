namespace Kable.Tests.Cases.Codecs;

using System.Buffers;
using Kable.Codecs;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public class BinaryLengthEncodingLimitsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoByteHeader_RoundTripsMaximumRepresentableLength(bool bigEndian)
    {
        var codec = new BinaryLengthPrefixedCodec(2, bigEndian);
        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(new byte[65535], writer);
        var input = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref input, out var decoded).ShouldBeTrue();
        decoded.Length.ShouldBe(65535);
        input.IsEmpty.ShouldBeTrue();
    }

    [Theory]
    [InlineData(2, 65536, 65536)]
    [InlineData(4, 50, 51)]
    public void OversizedPayload_IsRejectedBeforeWriting(int header, int limit, int size)
    {
        var codec = new BinaryLengthPrefixedCodec(header, maxFrameSize: limit);
        var writer = new ArrayBufferWriter<byte>();
        Should.Throw<ArgumentOutOfRangeException>(() => codec.Encode(new byte[size], writer));
        writer.WrittenCount.ShouldBe(0);
    }
}
