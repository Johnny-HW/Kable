namespace Kable.SharedMemory.Tests.Connections;

using Common.Testing.Traits;
using Kable.SharedMemory.Connections;
using Kable.SharedMemory.Memory;
using Kable.SharedMemory.Tests.Transports;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class ManagedConnectionTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(131072)]
    public async Task NewConnection_HasMatchingGeneration_AndBidirectionalData(int length)
    {
        string name = "managed_" + Guid.NewGuid().ToString("N");
        await using var listener = new SharedMemoryServerListener(name, 1024);
        var (server, client) = await ConnectAsync(listener, name);
        await using var serverScope = server;
        await using var clientScope = client;
        server.SessionGeneration.ShouldNotBeNull();
        client.SessionGeneration.ShouldBe(server.SessionGeneration);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        byte[] outgoing = TransportTestSupport.Pattern(length);
        Task<byte[]> atServer = TransportTestSupport.ReceiveAsync(server.Input, length, timeout.Token);
        await client.Output.WriteAsync(outgoing, timeout.Token);
        (await atServer).ShouldBe(outgoing);
        Task<byte[]> atClient = TransportTestSupport.ReceiveAsync(client.Input, length, timeout.Token);
        await server.Output.WriteAsync(outgoing, timeout.Token);
        (await atClient).ShouldBe(outgoing);
    }

    [Fact]
    public async Task Reconnect_OldMappingStillHeld_UsesFreshMapping()
    {
        string name = "restart_" + Guid.NewGuid().ToString("N");
        await using var listener = new SharedMemoryServerListener(name, 256);
        var (firstServer, firstClient) = await ConnectAsync(listener, name);
        await using var oldServerScope = firstServer;
        using var oldMapping = SharedMemoryRingBuffer.Open(
            SharedMemoryHandshake.SessionName(name, firstServer.SessionGeneration!.Value) + "_s2c");
        await firstClient.DisposeAsync();
        await WaitClosedAsync(firstServer.ConnectionClosed);
        var (secondServer, secondClient) = await ConnectAsync(listener, name);
        await using var serverScope = secondServer;
        await using var clientScope = secondClient;
        secondServer.SessionGeneration.ShouldNotBe(firstServer.SessionGeneration);
        oldMapping.IsClosed.ShouldBeTrue();
        oldMapping.Write(new byte[] { 99 }).ShouldBe(0);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await secondServer.Output.WriteAsync(new byte[] { 42 }, timeout.Token);
        (await TransportTestSupport.ReceiveAsync(secondClient.Input, 1, timeout.Token)).ShouldBe(new byte[] { 42 });
    }

    [Fact]
    public async Task SecondClient_WhenUiActive_CannotReplaceActiveUi()
    {
        string name = "busy_" + Guid.NewGuid().ToString("N");
        await using var listener = new SharedMemoryServerListener(name);
        var (server, client) = await ConnectAsync(listener, name);
        await using var serverScope = server;
        await using var clientScope = client;
        using var cancelAccept = new CancellationTokenSource();
        Task pending = listener.AcceptAsync(cancelAccept.Token).AsTask();
        await Should.ThrowAsync<TimeoutException>(() => new SharedMemoryClientFactory(name, 100).ConnectAsync().AsTask());
        client.ConnectionClosed.IsCancellationRequested.ShouldBeFalse();
        await client.Output.WriteAsync(new byte[] { 17 });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        (await TransportTestSupport.ReceiveAsync(server.Input, 1, timeout.Token)).ShouldBe(new byte[] { 17 });
        cancelAccept.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task DuplicateListener_IsRejected_WithoutDisruptingFirst()
    {
        string name = "listener_" + Guid.NewGuid().ToString("N");
        await using var listener = new SharedMemoryServerListener(name);
        Should.Throw<IOException>(() => new SharedMemoryServerListener(name));
        var (server, client) = await ConnectAsync(listener, name);
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    [Fact]
    public async Task AcceptAsync_AfterCanceledAccept_SucceedsOnSubsequentAccept()
    {
        string name = "accept_cancel_" + Guid.NewGuid().ToString("N");
        await using var listener = new SharedMemoryServerListener(name);
        using var cancel = new CancellationTokenSource();
        Task pending = listener.AcceptAsync(cancel.Token).AsTask();
        cancel.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => pending);
        var (server, client) = await ConnectAsync(listener, name);
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    [Fact]
    public async Task DisposeListener_CancelsPendingAccept_AndAllowsNewListener()
    {
        string name = "stop_" + Guid.NewGuid().ToString("N");
        var listener = new SharedMemoryServerListener(name);
        Task pending = listener.AcceptAsync().AsTask();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => await listener.DisposeAsync()));
        await Should.ThrowAsync<OperationCanceledException>(() => pending);
        await using var replacement = new SharedMemoryServerListener(name);
    }

    internal static async Task<(SharedMemoryConnectionContext Server, SharedMemoryConnectionContext Client)> ConnectAsync(
        SharedMemoryServerListener listener, string name)
    {
        var accepted = listener.AcceptAsync().AsTask();
        var client = (SharedMemoryConnectionContext)await new SharedMemoryClientFactory(name).ConnectAsync();
        await accepted.WaitAsync(TimeSpan.FromSeconds(5));
        var server = (SharedMemoryConnectionContext)await accepted;
        return (server, client);
    }

    internal static async Task WaitClosedAsync(CancellationToken closed)
        => await Should.ThrowAsync<OperationCanceledException>(() =>
            Task.Delay(Timeout.Infinite, closed).WaitAsync(TimeSpan.FromSeconds(5)));
}
