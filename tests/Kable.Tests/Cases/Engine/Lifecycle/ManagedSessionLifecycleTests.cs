namespace Kable.Tests.Cases.Engine.Lifecycle;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Engine.Lifecycle;
using Kable.Exceptions;
using Kable.Observability;
using Xunit;

public sealed class ManagedSessionLifecycleTests
{
    [Fact]
    public async Task OwnedSession_ConnectDisconnectDispose_PreservesSessionAcrossDisconnect()
    {
        var session = new FakeLifecycleSession();
        await using var lifecycle = new ManagedSessionLifecycle<string>(session);

        Assert.False(lifecycle.IsConnected);
        Assert.Same(session, lifecycle.CurrentSession);

        bool connectedHookRan = false;
        await lifecycle.ConnectAsync((s, _) =>
        {
            connectedHookRan = true;
            Assert.Same(session, s);
            return Task.CompletedTask;
        });

        Assert.True(connectedHookRan);
        Assert.True(lifecycle.IsConnected);
        Assert.Equal(1, session.StartCount);
        Assert.Same(session, lifecycle.RequireSession("not connected"));

        bool disconnectingHookRan = false;
        await lifecycle.DisconnectAsync((s, _) =>
        {
            disconnectingHookRan = true;
            Assert.Same(session, s);
            return Task.CompletedTask;
        });

        Assert.True(disconnectingHookRan);
        Assert.False(lifecycle.IsConnected);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(0, session.DisposeCount);

        await lifecycle.DisposeAsync();
        Assert.Equal(1, session.DisposeCount);
        Assert.Null(lifecycle.CurrentSession);
    }

    [Fact]
    public async Task FactorySession_CreatesOnConnect_DisposesOnDisconnect_AndAllowsReconnect()
    {
        var created = new List<FakeLifecycleSession>();
        await using var lifecycle = new ManagedSessionLifecycle<string>(() =>
        {
            var s = new FakeLifecycleSession();
            created.Add(s);
            return s;
        });

        Assert.False(lifecycle.IsConnected);
        Assert.Null(lifecycle.CurrentSession);
        Assert.Throws<DeviceDisconnectedException>(() => lifecycle.RequireSession("Call ConnectAsync first."));

        await lifecycle.ConnectAsync();
        Assert.Single(created);
        Assert.True(lifecycle.IsConnected);
        Assert.Same(created[0], lifecycle.RequireSession("Call ConnectAsync first."));

        await lifecycle.DisconnectAsync();
        Assert.False(lifecycle.IsConnected);
        Assert.Null(lifecycle.CurrentSession);
        Assert.Equal(1, created[0].StopCount);
        Assert.Equal(1, created[0].DisposeCount);

        await lifecycle.ConnectAsync();
        Assert.Equal(2, created.Count);
        Assert.True(lifecycle.IsConnected);
        Assert.Same(created[1], lifecycle.CurrentSession);
    }

    [Fact]
    public async Task FactorySession_ConnectFailure_RunsFailureHookAndDisposesSession()
    {
        var session = new FakeLifecycleSession();
        bool failedHookRan = false;

        await using var lifecycle = new ManagedSessionLifecycle<string>(() => session);

        await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.ConnectAsync(
            onConnectedAsync: (_, _) => throw new InvalidOperationException("handshake failed"),
            onConnectFailedAsync: () =>
            {
                failedHookRan = true;
                return Task.CompletedTask;
            }));

        Assert.True(failedHookRan);
        Assert.False(lifecycle.IsConnected);
        Assert.Null(lifecycle.CurrentSession);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task ConnectAsync_ConcurrentWithDisposeAsync_SerializesViaLifecycleGate()
    {
        var session = new FakeLifecycleSession();
        var startEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStartAsync = async ct =>
        {
            startEntered.TrySetResult();
            await releaseStart.Task.WaitAsync(ct);
        };

        var lifecycle = new ManagedSessionLifecycle<string>(session);
        var connectTask = lifecycle.ConnectAsync();
        await startEntered.Task;

        var disposeTask = lifecycle.DisposeAsync().AsTask();
        await Task.Delay(40);

        Assert.False(disposeTask.IsCompleted);
        Assert.Equal(0, session.DisposeCount);

        releaseStart.TrySetResult();
        await connectTask;
        await disposeTask;

        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task DisposeAsync_ConcurrentCalls_AwaitSameDisposalAndDisposeOnce()
    {
        var session = new FakeLifecycleSession();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            stopEntered.TrySetResult();
            await releaseStop.Task;
        };

        var lifecycle = new ManagedSessionLifecycle<string>(session);
        var dispose1 = lifecycle.DisposeAsync().AsTask();
        await stopEntered.Task;

        var dispose2 = lifecycle.DisposeAsync().AsTask();
        await Task.Delay(40);
        Assert.False(dispose2.IsCompleted);

        releaseStop.TrySetResult();
        await Task.WhenAll(dispose1, dispose2);

        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task ConnectAndDisconnect_QueuedBehindGateWhenDisposed_HandleGracefully()
    {
        var session = new FakeLifecycleSession();
        var stopEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.OnStopAsync = async () =>
        {
            if (stopEntered.TrySetResult())
            {
                await releaseStop.Task;
            }
        };

        var lifecycle = new ManagedSessionLifecycle<string>(session);
        var initialDisconnect = lifecycle.DisconnectAsync();
        await stopEntered.Task;

        var queuedConnect = lifecycle.ConnectAsync();
        var queuedDisconnect = lifecycle.DisconnectAsync();
        await Task.Delay(30);

        var disposeTask = lifecycle.DisposeAsync().AsTask();
        releaseStop.TrySetResult();

        await initialDisconnect;
        await Assert.ThrowsAsync<ObjectDisposedException>(() => queuedConnect);
        await queuedDisconnect;
        await disposeTask;

        Assert.Equal(1, session.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => lifecycle.RequireSession("disposed"));
    }

    [Fact]
    public async Task ConcurrentDisconnectAndDispose_RaceRepeatedly_NeverThrowsObjectDisposedFromDisconnect()
    {
        for (int i = 0; i < 50; i++)
        {
            var session = new FakeLifecycleSession();
            var lifecycle = new ManagedSessionLifecycle<string>(session);
            await lifecycle.ConnectAsync();

            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var t1 = Task.Run(async () =>
            {
                await gate.Task;
                await lifecycle.DisconnectAsync();
            });
            var t2 = Task.Run(async () =>
            {
                await gate.Task;
                await lifecycle.DisposeAsync();
            });

            gate.TrySetResult();
            await Task.WhenAll(t1, t2);
            Assert.Equal(1, session.DisposeCount);
        }
    }

    private sealed class FakeLifecycleSession : IDeviceSession<string>
    {
        public bool IsConnected { get; private set; }
        public CommHealthMetrics HealthMetrics => CommHealthMetrics.Empty;
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Func<CancellationToken, Task>? OnStartAsync { get; set; }
        public Func<Task>? OnStopAsync { get; set; }
        public IAsyncEnumerable<string> Stream => EmptyStreamAsync();

        public async ValueTask StartAsync(CancellationToken ct = default)
        {
            StartCount++;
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

        public ValueTask SendAsync(string message, CancellationToken ct = default) => ValueTask.CompletedTask;
        public ValueTask SendUrgentAsync(string urgentMessage) => ValueTask.CompletedTask;
        public ValueTask<TResponse> RequestAsync<TResponse>(string request, TimeSpan timeout, CancellationToken ct = default)
            => ValueTask.FromException<TResponse>(new NotSupportedException());

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            IsConnected = false;
            return ValueTask.CompletedTask;
        }

        private static async IAsyncEnumerable<string> EmptyStreamAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
