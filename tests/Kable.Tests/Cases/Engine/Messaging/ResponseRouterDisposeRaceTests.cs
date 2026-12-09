namespace Kable.Tests.Cases.Engine.Messaging;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Codecs;
using Kable.Engine;
using Kable.Engine.Messaging;
using Kable.Exceptions;
using Kable.Transports;
using Xunit;

public sealed class ResponseRouterDisposeRaceTests
{
    [Fact]
    public void EndFifo_AfterDispose_DoesNotThrowObjectDisposedException()
    {
        var router = new ResponseRouter<string>(new AsciiLineCodec());
        router.TryAcquireFifoFast().Should().BeTrue();
        router.BeginFifo(TimeSpan.FromSeconds(5), CancellationToken.None);

        router.Dispose();

        var act = () => router.EndFifo();
        act.Should().NotThrow();
    }

    [Fact]
    public async Task AcquireAndBeginFifo_AfterDispose_ThrowsDeviceDisconnectedException()
    {
        var router = new ResponseRouter<string>(new AsciiLineCodec());
        router.Dispose();

        Action acquireFast = () => router.TryAcquireFifoFast();
        Func<Task> waitAsync = () => router.WaitForFifoAsync(CancellationToken.None);
        Action beginFifo = () => router.BeginFifo(TimeSpan.FromSeconds(1), CancellationToken.None);

        acquireFast.Should().Throw<DeviceDisconnectedException>();
        await waitAsync.Should().ThrowAsync<DeviceDisconnectedException>();
        beginFifo.Should().Throw<DeviceDisconnectedException>();
    }

    [Fact]
    public async Task WaitForFifoAsync_FailAllAndDispose_ImmediatelyFaultQueuedWaiters()
    {
        using var router1 = new ResponseRouter<string>(new AsciiLineCodec());
        router1.TryAcquireFifoFast().Should().BeTrue();

        using var cts = new CancellationTokenSource();
        var canceledWaiter = router1.WaitForFifoAsync(cts.Token);
        var failedWaiter = router1.WaitForFifoAsync(CancellationToken.None);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledWaiter.WaitAsync(TimeSpan.FromSeconds(2)));
        router1.TryAcquireFifoFast().Should().BeFalse("canceling a queued waiter must not release the active permit");

        var expected = new IOException("transport dropped");
        router1.FailAll(expected);
        var thrown = await Assert.ThrowsAsync<IOException>(() => failedWaiter.WaitAsync(TimeSpan.FromSeconds(2)));
        thrown.Should().BeSameAs(expected);
        router1.EndFifo();

        var router2 = new ResponseRouter<string>(new AsciiLineCodec());
        router2.TryAcquireFifoFast().Should().BeTrue();
        var disposedWaiter = router2.WaitForFifoAsync(CancellationToken.None);
        router2.Dispose();
        await Assert.ThrowsAsync<DeviceDisconnectedException>(() => disposedWaiter.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task ConcurrentFifoRequestsAndDisposeAsync_NeverSurfaceObjectDisposedException()
    {
        for (int i = 0; i < 50; i++)
        {
            var (client, server) = InMemoryConnectionContext.CreatePair();
            var session = new KableSession<string>(new SingleFactory(client), new AsciiLineCodec());
            try
            {
                await session.StartAsync();

                var active = session.RequestAsync<string>("REQ1", TimeSpan.FromSeconds(5)).AsTask();
                var queued = session.RequestAsync<string>("REQ2", TimeSpan.FromSeconds(5)).AsTask();

                await session.DisposeAsync();

                var activeEx = await Record.ExceptionAsync(() => active.WaitAsync(TimeSpan.FromSeconds(3)));
                var queuedEx = await Record.ExceptionAsync(() => queued.WaitAsync(TimeSpan.FromSeconds(3)));

                activeEx.Should().Match<Exception>(e => e is DeviceDisconnectedException || e is OperationCanceledException);
                queuedEx.Should().Match<Exception>(e => e is DeviceDisconnectedException || e is OperationCanceledException);
            }
            finally
            {
                await server.DisposeAsync();
            }
        }
    }

    private sealed class SingleFactory(Core.IConnectionContext context) : Core.IConnectionFactory
    {
        public ValueTask<Core.IConnectionContext> ConnectAsync(CancellationToken ct = default) => ValueTask.FromResult(context);
    }
}
