namespace Kable.Tests.Cases.Engine.Messaging;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Codecs;
using Kable.Engine;
using Kable.Observability;
using Kable.Tests.Fixtures;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class SessionSnapshotTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RawSnapshots_AreCreatedOnlyForEnabledObserver(bool correlation, bool observe)
    {
        var factory = new TestMemoryConnectionFactory();
        var request = new CountingMessage(1);
        var response = new CountingMessage(2);
        var observer = observe ? new CommObserver() : null;
        await using var session = new KableSession<CountingMessage>(factory,
            new CountingCodec(correlation, response), observer);
        await session.StartAsync();
        var pending = session.RequestAsync<CountingMessage>(request, TimeSpan.FromSeconds(5)).AsTask();
        var sent = await factory.Context.RemoteRead.ReadAsync();
        factory.Context.RemoteRead.AdvanceTo(sent.Buffer.End);
        await factory.Context.RemoteWrite.WriteAsync(new byte[] { 2 });
        (await pending).ShouldBeSameAs(response);
        request.Calls.ShouldBe(observe ? 1 : 0);
        response.Calls.ShouldBe(observe ? 1 : 0);
        if (observer != null)
        {
            var traces = new List<PacketTraceRecord>();
            while (observer.CommandStream.TryRead(out var trace)) traces.Add(trace);
            var tx = traces.Where(t => t.Tag == "REQ_TX").ShouldHaveSingleItem();
            var rx = traces.Where(t => t.Tag == "RESP_RX").ShouldHaveSingleItem();
            tx.Direction.ShouldBe(PacketDirection.Tx);
            rx.Direction.ShouldBe(PacketDirection.Rx);
            tx.RawBytes.ToArray().ShouldBe(new byte[] { 1 });
            rx.RawBytes.ToArray().ShouldBe(new byte[] { 2 });
        }
    }

    private sealed class CountingMessage(byte value) : IRawByteProvider
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public ReadOnlyMemory<byte> ToRawBytes()
        {
            Interlocked.Increment(ref _calls);
            return new byte[] { value };
        }
    }

    private sealed class CountingCodec(bool correlation, CountingMessage response) : IProtocolCodec<CountingMessage>
    {
        public bool SupportsCorrelationId => correlation;
        public string? ExtractCorrelationId(CountingMessage message) => correlation ? "1" : null;
        public bool IsAutonomousMessage(CountingMessage message) => false;
        public void Encode(CountingMessage message, IBufferWriter<byte> output)
        {
            output.GetSpan(1)[0] = 1;
            output.Advance(1);
        }
        public bool TryDecode(ref ReadOnlySequence<byte> buffer, out CountingMessage message)
        {
            message = response;
            if (buffer.IsEmpty) return false;
            buffer = buffer.Slice(1);
            return true;
        }
    }
}
