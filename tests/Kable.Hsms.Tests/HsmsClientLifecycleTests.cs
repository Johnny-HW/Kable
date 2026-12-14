namespace Kable.Hsms.Tests;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine;
using Kable.Hsms.Protocol;
using Kable.Observability;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class HsmsClientLifecycleTests
{
    [Fact]
    public async Task ConnectAsync_ConcurrentWithDisposeAsync_SerializesViaLifecycleGate()
    {
        var session = new FakeHsmsSession();
        var startEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStartAsync = async ct =>
        {
            startEntered.TrySetResult();
            await releaseStart.Task.WaitAsync(ct);
        };

        var client = new HsmsClient(session, new HsmsOptions { SessionId = 1 });
        var connectTask = client.ConnectAsync();
        await startEntered.Task;

        var disposeTask = client.DisposeAsync().AsTask();
        await Task.Delay(40);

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
        var session = new FakeHsmsSession();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            stopEntered.TrySetResult();
            await releaseStop.Task;
        };

        var client = new HsmsClient(session, new HsmsOptions { SessionId = 1 });
        var dispose1 = client.DisposeAsync().AsTask();
        await stopEntered.Task;

        var dispose2 = client.DisposeAsync().AsTask();
        await Task.Delay(40);
        dispose2.IsCompleted.ShouldBeFalse();

        releaseStop.TrySetResult();
        await Task.WhenAll(dispose1, dispose2);

        session.DisposeCount.ShouldBe(1);
    }

    [Fact]
    public async Task ConnectAndDisconnect_QueuedBehindGateWhenDisposed_CheckDisposedAfterGate()
    {
        var session = new FakeHsmsSession();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            if (stopEntered.TrySetResult())
            {
                await releaseStop.Task;
            }
        };

        var client = new HsmsClient(session, new HsmsOptions { SessionId = 1 });
        var initialDisconnect = client.DisconnectAsync();
        await stopEntered.Task;

        var queuedConnect = client.ConnectAsync();
        var queuedDisconnect = client.DisconnectAsync();
        await Task.Delay(30);

        var disposeTask = client.DisposeAsync().AsTask();
        releaseStop.TrySetResult();

        await initialDisconnect;
        await Should.ThrowAsync<ObjectDisposedException>(() => queuedConnect);
        await queuedDisconnect;
        await disposeTask;

        session.DisposeCount.ShouldBe(1);
    }

    private sealed class FakeHsmsSession : IDeviceSession<HsmsMessage>
    {
        public bool IsConnected { get; private set; }

        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;

        public int StopCount { get; private set; }

        public int DisposeCount { get; private set; }

        public Func<CancellationToken, Task>? OnStartAsync { get; set; }

        public Func<Task>? OnStopAsync { get; set; }

        public IAsyncEnumerable<HsmsMessage> Stream => EmptyStreamAsync();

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

        public ValueTask SendAsync(HsmsMessage message, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask SendUrgentAsync(HsmsMessage urgentMessage) => ValueTask.CompletedTask;

        public ValueTask<TResponse> RequestAsync<TResponse>(HsmsMessage request, TimeSpan timeout, CancellationToken ct = default)
        {
            var rsp = HsmsMessage.CreateSelectResponse(request.Header.SystemBytes, selectStatus: 0, request.Header.SessionId);
            return ValueTask.FromResult((TResponse)(object)rsp);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        private static async IAsyncEnumerable<HsmsMessage> EmptyStreamAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
