namespace Kable.Modbus.Tests.Codecs;

using System.Buffers;
using Common.Testing.Traits;
using Kable.Core;
using Kable.Engine;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Kable.Transports;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusTcpDecoderProgressTests
{
    [Fact]
    public async Task TryDecode_GarbageAndCompleteReplyInSameRead_NeedsNoAdditionalBytes()
    {
        var link = new PairLink();
        var codec = new ModbusTcpCodec();
        await using var session = new KableSession<ModbusTcpMessage>(link, codec);
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions { Timeout = TimeSpan.FromSeconds(1) });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await master.StartAsync(deadline.Token);
        var pending = master.ReadHoldingRegistersAsync(0, 1, ct: deadline.Token);
        var read = await link.Peer.Input.ReadAsync(deadline.Token);
        var input = read.Buffer;
        codec.TryDecode(ref input, out var request).ShouldBeTrue();
        request.ShouldNotBeNull();
        link.Peer.Input.AdvanceTo(read.Buffer.End);
        var output = new ArrayBufferWriter<byte>();
        codec.Encode(new(request.TransactionId, request.UnitId, 3, new byte[] { 2, 0, 7 }), output);
        byte[] combined = new byte[6 + output.WrittenCount];
        output.WrittenSpan.CopyTo(combined.AsSpan(6));
        await link.Peer.Output.WriteAsync(combined, deadline.Token);
        (await pending).ShouldBe(new ushort[] { 7 });
    }

    private sealed class PairLink : IConnectionFactory
    {
        private readonly InMemoryConnectionContext _client;
        internal InMemoryConnectionContext Peer { get; }
        internal PairLink() { (_client, Peer) = InMemoryConnectionContext.CreatePair(); }
        public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default) => new(_client);
    }
}
