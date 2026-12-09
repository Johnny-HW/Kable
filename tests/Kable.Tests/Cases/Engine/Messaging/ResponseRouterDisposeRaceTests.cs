namespace Kable.Tests.Cases.Engine.Messaging;

using System;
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
