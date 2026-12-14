namespace Kable.Tests.Cases.Codecs;

using System.Buffers;
using Kable.Codecs;
using Kable.Exceptions;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class FramingAuditRegressionTests
{
    [Fact]
    public void SameMarkerDecodesPayloadAndPreservesNextFrame()
    {
        var codec = new BytesCodec(new() { StartMarker = 0x7E, EndDelimiter = [0x7E] });
        var sequence = new ReadOnlySequence<byte>(new byte[] { 0x7E, 1, 2, 0x7E, 0x7E, 3, 0x7E });
        codec.TryDecode(ref sequence, out var first).ShouldBeTrue();
        first.ShouldBe(new byte[] { 1, 2 });
        codec.TryDecode(ref sequence, out var second).ShouldBeTrue();
        second.ShouldBe(new byte[] { 3 });
    }

    [Fact]
    public void OversizeDiagnosticPreservesOriginalLength()
    {
        var codec = new BytesCodec(new() { MaxFrameSize = 4 });
        var sequence = new ReadOnlySequence<byte>(new byte[] { 1, 2, 3, 4, 5 });
        var error = Should.Throw<ProtocolViolationException>(() => codec.TryDecode(ref sequence, out _));
        error.Message.ShouldContain("5 > 4");
        sequence.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void MissingLengthFieldMarkerReportsRejectedLength()
    {
        var codec = new LengthBytesCodec();
        var sequence = new ReadOnlySequence<byte>(new byte[] { 1, 2, 3, 4, 5 });
        var error = Should.Throw<ProtocolViolationException>(() => codec.TryDecode(ref sequence, out _));
        error.Message.ShouldContain("5 > 4");
        sequence.IsEmpty.ShouldBeTrue();
    }

    private sealed class LengthBytesCodec() : LengthFieldCodec<byte[]>(new()
    {
        HeaderMarker = 0x7E, MaxFrameSize = 4
    })
    {
        protected override bool TryDecodePayload(in ReadOnlySequence<byte> sequence, out byte[] message)
        {
            message = sequence.ToArray();
            return true;
        }
        public override void Encode(byte[] message, IBufferWriter<byte> output) => throw new NotSupportedException();
    }

    private sealed class BytesCodec(DelimitedFrameOptions options) : DelimitedFrameCodec<byte[]>(options)
    {
        protected override bool TryDecodePayload(in ReadOnlySequence<byte> sequence, out byte[] message)
        {
            message = sequence.ToArray();
            return true;
        }
        public override void Encode(byte[] message, IBufferWriter<byte> output) => throw new NotSupportedException();
    }
}
