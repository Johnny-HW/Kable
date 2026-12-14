namespace Kable.SharedMemory.Tests.Transports;

using System.Text;
using Common.Testing.Traits;
using Kable.Codecs;
using Kable.Core;
using Kable.Engine;
using Kable.Exceptions;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class TransportCancellationTests
{
    [Fact]
    public async Task CancelCallerRead_DoesNotAbortNextRead_OrConnection()
    {
        string name = "read_cancel_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 256);
        await using var client = SharedMemoryTransport.ConnectClientEndpoint(name);
        using var cancellation = new CancellationTokenSource();
        var pending = server.Input.ReadAsync(cancellation.Token).AsTask();
        cancellation.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => pending);
        server.ConnectionClosed.IsCancellationRequested.ShouldBeFalse();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.Output.WriteAsync(new byte[] { 27 }, timeout.Token);
        (await TransportTestSupport.ReceiveAsync(server.Input, 1, timeout.Token)).ShouldBe(new byte[] { 27 });
    }

    [Fact]
    public async Task PeerCloses_WhileOutputSaturated_LocalPumpExits()
    {
        string name = "peer_full_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 256);
        await using var client = SharedMemoryTransport.ConnectClientEndpoint(name);
        CancellationToken closed = client.ConnectionClosed;
        var send = client.Output.WriteAsync(TransportTestSupport.Pattern(1048576)).AsTask();
        var first = await server.Input.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        send.IsCompleted.ShouldBeFalse();
        await server.DisposeAsync();
        // Pipe flush may complete as the reader advances; it is not a peer acknowledgement.
        await send.WaitAsync(TimeSpan.FromSeconds(5));
        await Should.ThrowAsync<OperationCanceledException>(() =>
            Task.Delay(Timeout.Infinite, closed).WaitAsync(TimeSpan.FromSeconds(5)));
        server.Input.AdvanceTo(first.Buffer.End);
    }

    [Fact]
    public async Task PeerDisconnect_FailsPendingSessionRequest_WithoutWaitingForTimeout()
    {
        string name = "session_close_" + Guid.NewGuid().ToString("N");
        await using var server = SharedMemoryTransport.CreateServerEndpoint(name, 256);
        await using var client = SharedMemoryTransport.ConnectClientEndpoint(name);
        await using var session = new KableSession<string>(new Factory(client), new AsciiLineCodec());
        await session.StartAsync();
        Task<string> request = session.RequestAsync<string>("PING", TimeSpan.FromSeconds(30)).AsTask();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        (await TransportTestSupport.ReceiveAsync(server.Input, 5, timeout.Token))
            .ShouldBe(Encoding.ASCII.GetBytes("PING\n"));
        await server.DisposeAsync();
        await Should.ThrowAsync<DeviceDisconnectedException>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed class Factory(IConnectionContext context) : IConnectionFactory
    {
        public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default) => new(context);
    }
}
