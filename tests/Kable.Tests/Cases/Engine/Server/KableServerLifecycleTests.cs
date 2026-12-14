namespace Kable.Tests.Cases.Engine.Server;

using System;
using System.Buffers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Core;
using Kable.Engine;
using Kable.Tests.Fixtures;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class KableServerLifecycleTests
{
    private sealed class SimpleTestCodec : IProtocolCodec<string>
    {
        public bool SupportsCorrelationId => false;
        public bool TryDecode(ref ReadOnlySequence<byte> buffer, out string message)
        {
            var reader = new SequenceReader<byte>(buffer);
            if (reader.TryReadTo(out ReadOnlySequence<byte> line, 0x0A))
            {
                message = Encoding.UTF8.GetString(BuffersExtensions.ToArray(line));
                buffer = buffer.Slice(reader.Position);
                return true;
            }
            message = string.Empty;
            return false;
        }

        public void Encode(string message, IBufferWriter<byte> output)
        {
            var bytes = Encoding.UTF8.GetBytes(message + "\n");
            BuffersExtensions.Write(output, bytes.AsSpan());
        }

        public string? ExtractCorrelationId(string message) => null;
        public bool IsAutonomousMessage(string message) => true;
    }

    [Fact]
    public async Task StartAndStop_ChangesRunningStateAndStopsListener()
    {
        var listener = new TestMemoryConnectionListener();
        await using var server = new KableServer<string>(listener, () => new SimpleTestCodec());

        server.IsRunning.ShouldBeFalse();
        await server.StartAsync();
        server.IsRunning.ShouldBeTrue();

        await server.StopAsync(TimeSpan.FromSeconds(1));
        server.IsRunning.ShouldBeFalse();
        listener.IsStopped.ShouldBeTrue();
    }

    [Fact]
    public async Task MultipleClients_ConnectAndDisconnect_UpdatesSessionCountAndFiresEvents()
    {
        var listener = new TestMemoryConnectionListener();
        await using var server = new KableServer<string>(listener, () => new SimpleTestCodec());

        var connectedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnectedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        server.ClientConnected += (_, e) => connectedTcs.TrySetResult(e.Session.ConnectionId);
        server.ClientDisconnected += (_, e) => disconnectedTcs.TrySetResult(e.Session.ConnectionId);

        await server.StartAsync();

        var (serverSide, clientSide) = TestDuplexPipePair.Create();
        listener.EnqueueConnection(serverSide);

        var connId = await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        connId.ShouldBe(serverSide.ConnectionId);
        server.ActiveSessionCount.ShouldBe(1);
        server.TryGetSession(connId, out var session).ShouldBeTrue();
        session!.IsConnected.ShouldBeTrue();

        // Disconnect remote client
        await clientSide.DisposeAsync();

        var discConnId = await disconnectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        discConnId.ShouldBe(connId);
        server.ActiveSessionCount.ShouldBe(0);
        server.TryGetSession(connId, out _).ShouldBeFalse();
    }

    [Fact]
    public async Task StopAsync_WithActiveSessions_TerminatesSessionsAndAbortsWithinTimeout()
    {
        var listener = new TestMemoryConnectionListener();
        await using var server = new KableServer<string>(listener, () => new SimpleTestCodec());
        await server.StartAsync();

        var (serverSide, clientSide) = TestDuplexPipePair.Create();
        var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ClientConnected += (_, _) => connectedTcs.TrySetResult(true);

        listener.EnqueueConnection(serverSide);
        await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        server.ActiveSessionCount.ShouldBe(1);

        // Stop with a short timeout to enforce Abort cleanup
        await server.StopAsync(TimeSpan.FromMilliseconds(200));

        server.IsRunning.ShouldBeFalse();
        server.ActiveSessionCount.ShouldBe(0);
        serverSide.ConnectionClosed.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task StopAsync_ConcurrentCalls_AreSafeAndIdempotent()
    {
        var listener = new TestMemoryConnectionListener();
        await using var server = new KableServer<string>(listener, () => new SimpleTestCodec());
        await server.StartAsync();

        var t1 = Task.Run(() => server.StopAsync(TimeSpan.FromSeconds(1)));
        var t2 = Task.Run(() => server.StopAsync(TimeSpan.FromSeconds(1)));

        await Task.WhenAll(t1, t2);
        server.IsRunning.ShouldBeFalse();
    }
}
