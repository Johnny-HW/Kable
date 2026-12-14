namespace Kable.Tests.Cases.Engine.Lifecycle;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine;
using Kable.Engine.Lifecycle;
using Kable.Exceptions;
using Kable.Observability;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ManagedSessionLifecycleTests
{
    [Fact]
    public async Task OwnedSession_ConnectDisconnectDispose_PreservesSessionAcrossDisconnect()
    {
        var session = new FakeLifecycleSession();
        await using var lifecycle = new ManagedSessionLifecycle<string>(session);

        lifecycle.IsConnected.ShouldBeFalse();
        lifecycle.CurrentSession.ShouldBeSameAs(session);

        bool connectedHookRan = false;
        await lifecycle.ConnectAsync((s, _) =>
        {
            connectedHookRan = true;
            s.ShouldBeSameAs(session);
            return Task.CompletedTask;
        });

        connectedHookRan.ShouldBeTrue();
        lifecycle.IsConnected.ShouldBeTrue();
        session.StartCount.ShouldBe(1);
        lifecycle.RequireSession("not connected").ShouldBeSameAs(session);

        bool disconnectingHookRan = false;
        await lifecycle.DisconnectAsync((s, _) =>
        {
            disconnectingHookRan = true;
            s.ShouldBeSameAs(session);
            return Task.CompletedTask;
        });

        disconnectingHookRan.ShouldBeTrue();
        lifecycle.IsConnected.ShouldBeFalse();
        session.StopCount.ShouldBe(1);
        session.DisposeCount.ShouldBe(0);

        await lifecycle.DisposeAsync();
        session.DisposeCount.ShouldBe(1);
        lifecycle.CurrentSession.ShouldBeNull();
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

        lifecycle.IsConnected.ShouldBeFalse();
        lifecycle.CurrentSession.ShouldBeNull();
        Should.Throw<DeviceDisconnectedException>(() => lifecycle.RequireSession("Call ConnectAsync first."));

        await lifecycle.ConnectAsync();
        created.ShouldHaveSingleItem();
        lifecycle.IsConnected.ShouldBeTrue();
        lifecycle.RequireSession("Call ConnectAsync first.").ShouldBeSameAs(created[0]);

        await lifecycle.DisconnectAsync();
        lifecycle.IsConnected.ShouldBeFalse();
        lifecycle.CurrentSession.ShouldBeNull();
        created[0].StopCount.ShouldBe(1);
        created[0].DisposeCount.ShouldBe(1);

        await lifecycle.ConnectAsync();
        created.Count.ShouldBe(2);
        lifecycle.IsConnected.ShouldBeTrue();
        lifecycle.CurrentSession.ShouldBeSameAs(created[1]);
    }

    [Fact]
    public async Task FactorySession_ConnectFailure_RunsFailureHookAndDisposesSession()
    {
        var session = new FakeLifecycleSession();
        bool failedHookRan = false;

        await using var lifecycle = new ManagedSessionLifecycle<string>(() => session);

        await Should.ThrowAsync<InvalidOperationException>(() => lifecycle.ConnectAsync(
            onConnectedAsync: (_, _) => throw new InvalidOperationException("handshake failed"),
            onConnectFailedAsync: () =>
            {
                failedHookRan = true;
                return Task.CompletedTask;
            }));

        failedHookRan.ShouldBeTrue();
        lifecycle.IsConnected.ShouldBeFalse();
        lifecycle.CurrentSession.ShouldBeNull();
        session.StopCount.ShouldBe(1);
        session.DisposeCount.ShouldBe(1);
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
        await Task.Yield();
        dispose2.IsCompleted.ShouldBeFalse();

        releaseStop.TrySetResult();
        await Task.WhenAll(dispose1, dispose2);

        session.DisposeCount.ShouldBe(1);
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
        await Task.Yield();

        var disposeTask = lifecycle.DisposeAsync().AsTask();
        releaseStop.TrySetResult();

        await initialDisconnect;
        await Should.ThrowAsync<ObjectDisposedException>(() => queuedConnect);
        await queuedDisconnect;
        await disposeTask;

        session.DisposeCount.ShouldBe(1);
        Should.Throw<ObjectDisposedException>(() => lifecycle.RequireSession("disposed"));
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
            session.DisposeCount.ShouldBe(1);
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
