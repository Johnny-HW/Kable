namespace Kable.Tests.Cases.Channels;

using System.Buffers;
using Common.Testing.Traits;
using Kable.Channels;
using Kable.Codecs;
using Kable.Core;
using Kable.Transports;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class RtuNoiseRegressionTests
{
    [Fact]
    public async Task SendAndReceiveFrame_NoiseAndResponseInSameRead_DecodesWithoutAnotherWrite()
    {
        var (connection, peer) = InMemoryConnectionContext.CreatePair();
        await using var peerScope = peer;
        await using var channel = new KableModbusDeviceChannel(new Factory(connection));
        await channel.OpenAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        byte[] pdu = [1, 6, 0, 1, 0, 42];
        var request = channel.SendAndReceiveFrameAsync(pdu, TimeSpan.FromSeconds(2), deadline.Token).AsTask();
        var read = await peer.Input.ReadAsync(deadline.Token);
        peer.Input.AdvanceTo(read.Buffer.End);
        var writer = new ArrayBufferWriter<byte>();
        new ModbusRtuCodec().Encode(pdu, writer);
        await peer.Output.WriteAsync(new byte[] { 255 }.Concat(writer.WrittenMemory.ToArray()).ToArray(), deadline.Token);
        (await request).ShouldBe(writer.WrittenMemory.ToArray());
    }
    private sealed class Factory(IConnectionContext context) : IConnectionFactory
    {
        public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default) => new(context);
    }
}
