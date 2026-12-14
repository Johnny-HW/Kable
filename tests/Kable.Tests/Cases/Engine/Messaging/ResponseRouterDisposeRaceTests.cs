namespace Kable.Tests.Cases.Engine.Messaging;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Engine;
using Kable.Engine.Messaging;
using Kable.Exceptions;
using Kable.Transports;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ResponseRouterDisposeRaceTests
{
    [Fact]
    public void EndFifo_AfterDispose_DoesNotThrowObjectDisposedException()
    {
        var router = new ResponseRouter<string>(new AsciiLineCodec());
        router.TryAcquireFifoFast().ShouldBeTrue();
        router.BeginFifo(TimeSpan.FromSeconds(5), CancellationToken.None);

        router.Dispose();

        var act = () => router.EndFifo();
        Should.NotThrow(act);
    }

    [Fact]
    public async Task AcquireAndBeginFifo_AfterDispose_ThrowsDeviceDisconnectedException()
    {
        var router = new ResponseRouter<string>(new AsciiLineCodec());
        router.Dispose();

        Action acquireFast = () => router.TryAcquireFifoFast();
        Func<Task> waitAsync = () => router.WaitForFifoAsync(CancellationToken.None);
        Action beginFifo = () => router.BeginFifo(TimeSpan.FromSeconds(1), CancellationToken.None);

        Should.Throw<DeviceDisconnectedException>(acquireFast);
        await Should.ThrowAsync<DeviceDisconnectedException>(waitAsync);
        Should.Throw<DeviceDisconnectedException>(beginFifo);
    }

    [Fact]
    public async Task WaitForFifoAsync_FailAllAndDispose_ImmediatelyFaultQueuedWaiters()
    {
        using var router1 = new ResponseRouter<string>(new AsciiLineCodec());
        router1.TryAcquireFifoFast().ShouldBeTrue();

        using var cts = new CancellationTokenSource();
        var canceledWaiter = router1.WaitForFifoAsync(cts.Token);
        var failedWaiter = router1.WaitForFifoAsync(CancellationToken.None);

        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => canceledWaiter.WaitAsync(TimeSpan.FromSeconds(2)));
        router1.TryAcquireFifoFast().ShouldBeFalse("canceling a queued waiter must not release the active permit");

        var expected = new IOException("transport dropped");
        router1.FailAll(expected);
        var thrown = await Should.ThrowAsync<IOException>(() => failedWaiter.WaitAsync(TimeSpan.FromSeconds(2)));
        thrown.ShouldBeSameAs(expected);
        router1.EndFifo();

        var router2 = new ResponseRouter<string>(new AsciiLineCodec());
        router2.TryAcquireFifoFast().ShouldBeTrue();
        var disposedWaiter = router2.WaitForFifoAsync(CancellationToken.None);
        router2.Dispose();
        await Should.ThrowAsync<DeviceDisconnectedException>(() => disposedWaiter.WaitAsync(TimeSpan.FromSeconds(2)));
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

                activeEx.ShouldNotBeNull();
                (activeEx is DeviceDisconnectedException || activeEx is OperationCanceledException).ShouldBeTrue();
                queuedEx.ShouldNotBeNull();
                (queuedEx is DeviceDisconnectedException || queuedEx is OperationCanceledException).ShouldBeTrue();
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
