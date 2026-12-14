namespace Kable.Tests.Cases.Engine.Decoding;

using System.Buffers;
using Kable.Codecs;
using Kable.Engine;
using Kable.Tests.Fixtures;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class DecoderProgressTests
{
    [Fact]
    public void SuccessfulDecoderWithoutConsumptionIsRejected()
    {
        var decoder = new Kable.Engine.Decoding.FrameDecoder<string>(new NoProgressCodec());
        Should.Throw<Kable.Exceptions.ProtocolViolationException>(() =>
        {
            var bytes = new ReadOnlySequence<byte>(new byte[] { 1 });
            decoder.TryRead(ref bytes, out _);
        });
    }

    [Fact]
    public async Task PartialFrameWaitsForMoreInput()
    {
        var link = new DesignLink();
        await using var session = new KableSession<string>(link, new AsciiLineCodec());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await session.StartAsync(deadline.Token);
        var pending = session.RequestAsync<string>("Q", TimeSpan.FromSeconds(1), deadline.Token).AsTask();
        await link.ReadRequestAsync(deadline.Token); await link.SendAsync("REA", deadline.Token);
        pending.IsCompleted.ShouldBeFalse();
        await link.SendAsync("DY\n", deadline.Token);
        (await pending).ShouldBe("READY");
    }

    private sealed class NoProgressCodec : IProtocolCodec<string>
    {
        public bool SupportsCorrelationId => false;
        public bool TryDecode(ref ReadOnlySequence<byte> input, out string message) { message = "bad"; return true; }
        public void Encode(string message, IBufferWriter<byte> output) => throw new NotSupportedException();
        public string? ExtractCorrelationId(string message) => null;
        public bool IsAutonomousMessage(string message) => false;
    }
}
