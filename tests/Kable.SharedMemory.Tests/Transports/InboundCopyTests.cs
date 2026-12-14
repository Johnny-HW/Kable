namespace Kable.SharedMemory.Tests.Transports;

using Common.Testing.Async;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class InboundCopyTests
{
    [Theory]
    [InlineData(1, 256, 1)]
    [InlineData(64, 256, 1)]
    [InlineData(4095, 256, 79)]
    [InlineData(4096, 8192, 4096)]
    [InlineData(4097, 8192, 4097)]
    [InlineData(65536, 256, 997)]
    [InlineData(65536, 65536, 65536)]
    [InlineData(1048576, 1024, 8191)]
    public async Task Transfer_AcrossChunkAndRingBoundaries_PreservesEveryByte(
        int length, int capacity, int chunkSize)
    {
        string name = "copy_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, capacity);
        await using var client = SharedMemoryTransport.ConnectClientEndpoint(name);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        byte[] payload = TransportTestSupport.Pattern(length);

        Task<byte[]> receive = TransportTestSupport.ReceiveAsync(server.Input, length, timeout.Token);
        await TransportTestSupport.SendAsync(client.Output, payload, chunkSize, timeout.Token);

        (await receive).ShouldBe(payload);
    }

    [Fact]
    public async Task FullDuplex_WrappedStreams_RemainIndependent()
    {
        string name = "duplex_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 1024);
        await using var client = SharedMemoryTransport.ConnectClientEndpoint(name);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        byte[] upstream = TransportTestSupport.Pattern(262144, 3);
        byte[] downstream = TransportTestSupport.Pattern(262177, 97);
        Task<byte[]> atServer = TransportTestSupport.ReceiveAsync(server.Input, upstream.Length, timeout.Token);
        Task<byte[]> atClient = TransportTestSupport.ReceiveAsync(client.Input, downstream.Length, timeout.Token);

        await Task.WhenAll(
            TransportTestSupport.SendAsync(client.Output, upstream, 511, timeout.Token),
            TransportTestSupport.SendAsync(server.Output, downstream, 4097, timeout.Token));

        (await atServer).ShouldBe(upstream);
        (await atClient).ShouldBe(downstream);
    }

    [Fact]
    public async Task SlowConsumer_UnderBackpressure_ResumesWithoutLoss()
    {
        string name = "slow_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 256);
        await using var client = SharedMemoryTransport.ConnectClientEndpoint(name);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var held = new AsyncTestSignal();
        var resume = new AsyncTestSignal();
        byte[] payload = TransportTestSupport.Pattern(1048576);
        Task<byte[]> receive = TransportTestSupport.ReceiveAsync(server.Input, payload.Length, timeout.Token,
            async () => { held.Set(); await resume.WaitAsync(timeout.Token); });
        Task send = TransportTestSupport.SendAsync(client.Output, payload, payload.Length, timeout.Token);

        try
        {
            await held.WaitAsync(timeout.Token);
            send.IsCompleted.ShouldBeFalse();
        }
        finally { resume.TrySet(); }

        await send;
        (await receive).ShouldBe(payload);
    }
}
