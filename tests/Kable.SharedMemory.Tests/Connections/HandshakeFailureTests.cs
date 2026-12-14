namespace Kable.SharedMemory.Tests.Connections;

using System.IO.Pipes;
using Common.Testing.Traits;
using Kable.SharedMemory.Connections;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public class HandshakeFailureTests
{
    [Fact]
    public async Task MalformedRequest_IsRejected_AndNextClientCanConnect()
    {
        string name = "bad_request_" + Guid.NewGuid().ToString("N");
        await using var listener = new SharedMemoryServerListener(name);
        Task accept = listener.AcceptAsync().AsTask();
        using (var invalid = new NamedPipeClientStream(".", SharedMemoryHandshake.ControlName(name),
            PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await invalid.ConnectAsync(5000);
            await invalid.WriteAsync(new byte[8]);
            await Should.ThrowAsync<InvalidDataException>(() => accept);
        }
        var (server, client) = await ManagedConnectionTests.ConnectAsync(listener, name);
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    [Fact]
    public async Task SilentHandshake_TimesOut_WithoutStoppingListener()
    {
        string name = "silent_" + Guid.NewGuid().ToString("N");
        await using var listener = new SharedMemoryServerListener(name, handshakeTimeoutMs: 100);
        Task accept = listener.AcceptAsync().AsTask();
        using (var silent = new NamedPipeClientStream(".", SharedMemoryHandshake.ControlName(name),
            PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await silent.ConnectAsync(5000);
            await Should.ThrowAsync<TimeoutException>(() => accept.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        var (server, client) = await ManagedConnectionTests.ConnectAsync(listener, name);
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    [Fact]
    public async Task ClientConnection_CanBeCanceled_AndDoesNotRetryForever()
    {
        string name = "absent_" + Guid.NewGuid().ToString("N");
        using var cancel = new CancellationTokenSource();
        Task pending = new SharedMemoryClientFactory(name).ConnectAsync(cancel.Token).AsTask();
        cancel.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => pending);
        await Should.ThrowAsync<TimeoutException>(() => new SharedMemoryClientFactory(name, 50).ConnectAsync().AsTask());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidOrMissingAck_ReleasesGeneration_AndAllowsNextConnection(bool disconnect)
    {
        string name = "bad_ack_" + Guid.NewGuid().ToString("N");
        await using var listener = new SharedMemoryServerListener(name);
        Task accept = listener.AcceptAsync().AsTask();
        using (var invalid = new NamedPipeClientStream(".", SharedMemoryHandshake.ControlName(name),
            PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await invalid.ConnectAsync(5000);
            await SharedMemoryHandshake.WriteRequestAsync(invalid, CancellationToken.None);
            Guid generation = await SharedMemoryHandshake.ReadReplyAsync(invalid, CancellationToken.None);
            using var held = Kable.SharedMemory.Memory.SharedMemoryRingBuffer.Open(
                SharedMemoryHandshake.SessionName(name, generation) + "_s2c");
            if (disconnect)
            {
                invalid.Dispose();
                await Should.ThrowAsync<EndOfStreamException>(() => accept);
            }
            else
            {
                await invalid.WriteAsync(new byte[] { 0 });
                await Should.ThrowAsync<InvalidDataException>(() => accept);
            }
            held.IsClosed.ShouldBeTrue();
        }
        var (server, client) = await ManagedConnectionTests.ConnectAsync(listener, name);
        await client.DisposeAsync();
        await server.DisposeAsync();
    }

    [Fact]
    public async Task MalformedServerReply_IsRejected_AndControlPipeCloses()
    {
        string name = "bad_reply_" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(SharedMemoryHandshake.ControlName(name), PipeDirection.InOut,
            1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task connect = new SharedMemoryClientFactory(name).ConnectAsync().AsTask();
        await server.WaitForConnectionAsync();
        await SharedMemoryHandshake.ReadRequestAsync(server, CancellationToken.None);
        await server.WriteAsync(new byte[24]);
        await Should.ThrowAsync<InvalidDataException>(() => connect);
        (await server.ReadAsync(new byte[1])).ShouldBe(0);
    }

    [Fact]
    public async Task ManyCanceledAccepts_OnDispose_DoNotBlockListenerDisposal()
    {
        string name = "queued_accept_" + Guid.NewGuid().ToString("N");
        var listener = new SharedMemoryServerListener(name);
        Task[] pending = Enumerable.Range(0, 16).Select(_ => listener.AcceptAsync().AsTask()).ToArray();
        await listener.DisposeAsync();
        foreach (Task task in pending)
        {
            await Should.ThrowAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }
}
