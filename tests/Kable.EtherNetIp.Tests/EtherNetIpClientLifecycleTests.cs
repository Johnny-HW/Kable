namespace Kable.EtherNetIp.Tests;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine;
using Kable.EtherNetIp.Protocol;
using Kable.Observability;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class EtherNetIpClientLifecycleTests
{
    [Fact]
    public async Task ConnectAsync_ConcurrentWithDisposeAsync_SerializesViaLifecycleGate()
    {
        var session = new FakeEtherNetIpSession();
        var startEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStartAsync = async ct =>
        {
            startEntered.TrySetResult();
            await releaseStart.Task.WaitAsync(ct);
        };

        var client = new EtherNetIpClient(session, new EtherNetIpOptions());
        var connectTask = client.ConnectAsync();
        await startEntered.Task;

        var disposeTask = client.DisposeAsync().AsTask();
        await Task.Yield();

        disposeTask.IsCompleted.ShouldBeFalse();
        session.DisposeCount.ShouldBe(0);

        releaseStart.TrySetResult();
        await connectTask;
        await disposeTask;

        session.StopCount.ShouldBe(1);
        session.DisposeCount.ShouldBe(1);
    }

    [Fact]
    public async Task DisposeAsync_ConcurrentCalls_AwaitSameDisposalAndDisposeOnce()
    {
        var session = new FakeEtherNetIpSession();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            stopEntered.TrySetResult();
            await releaseStop.Task;
        };

        var client = new EtherNetIpClient(session, new EtherNetIpOptions());
        var dispose1 = client.DisposeAsync().AsTask();
        await stopEntered.Task;

        var dispose2 = client.DisposeAsync().AsTask();
        await Task.Yield();
        dispose2.IsCompleted.ShouldBeFalse();

        releaseStop.TrySetResult();
        await Task.WhenAll(dispose1, dispose2);

        session.DisposeCount.ShouldBe(1);
    }

    [Fact]
    public async Task ConnectAndDisconnect_QueuedBehindGateWhenDisposed_CheckDisposedAfterGate()
    {
        var session = new FakeEtherNetIpSession();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            if (stopEntered.TrySetResult())
            {
                await releaseStop.Task;
            }
        };

        var client = new EtherNetIpClient(session, new EtherNetIpOptions());
        var initialDisconnect = client.DisconnectAsync();
        await stopEntered.Task;

        var queuedConnect = client.ConnectAsync();
        var queuedDisconnect = client.DisconnectAsync();
        await Task.Yield();

        var disposeTask = client.DisposeAsync().AsTask();
        releaseStop.TrySetResult();

        await initialDisconnect;
        await Should.ThrowAsync<ObjectDisposedException>(() => queuedConnect);
        await queuedDisconnect;
        await disposeTask;

        session.DisposeCount.ShouldBe(1);
    }

    private sealed class FakeEtherNetIpSession : IDeviceSession<EipFrame>
    {
        public bool IsConnected { get; private set; }
        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Func<CancellationToken, Task>? OnStartAsync { get; set; }
        public Func<Task>? OnStopAsync { get; set; }

        public IAsyncEnumerable<EipFrame> Stream => EmptyStreamAsync();

        public async ValueTask StartAsync(CancellationToken ct = default)
        {
            if (OnStartAsync != null)
            {
                await OnStartAsync(ct);
            }

            IsConnected = true;
        }

        public async ValueTask StopAsync()
        {
            StopCount++;
            IsConnected = false;
            if (OnStopAsync != null)
            {
                await OnStopAsync();
            }
        }

        public ValueTask SendAsync(EipFrame message, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask SendUrgentAsync(EipFrame urgentMessage) => ValueTask.CompletedTask;

        public ValueTask<TResponse> RequestAsync<TResponse>(EipFrame request, TimeSpan timeout, CancellationToken ct = default)
        {
            var header = new EipEncapsulationHeader(
                EipCommand.RegisterSession,
                Length: 4,
                SessionHandle: 0x0001_0001,
                Status: 0,
                SenderContext: request.Header.SenderContext,
                Options: 0);
            var rsp = new EipFrame(header, new byte[] { 0x01, 0x00, 0x00, 0x00 });
            return ValueTask.FromResult((TResponse)(object)rsp);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        private static async IAsyncEnumerable<EipFrame> EmptyStreamAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
