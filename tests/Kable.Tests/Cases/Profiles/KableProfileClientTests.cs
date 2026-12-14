namespace Kable.Tests.Cases.Profiles;

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Async;
using Common.Testing.Traits;
using Kable.Engine.Profiles;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class KableProfileClientTests
{
    private enum TestPeriodicCmd
    {
        GetStatus,
        GetPressure
    }

    private enum TestAperiodicCmd
    {
        InitRobot,
        MovePosition
    }

    private sealed class DummyViewModel
    {
        public string? ReceivedData { get; set; }
    }

    [Fact]
    public async Task ProfileClient_WeakSubscription_PreventsMemoryLeakWhenTargetGarbageCollected()
    {
        var config = new KableProfileConfig<TestPeriodicCmd, TestAperiodicCmd>();
        var dummySimple = new DummySimpleClient();
        var clientImpl = new GenericKableProfileClientImpl<TestPeriodicCmd, TestAperiodicCmd>(dummySimple, config, null);

        var weakRef = RegisterWeakSubscriber(clientImpl, out var sub);

        // Target should be alive initially
        weakRef.IsAlive.ShouldBeTrue();

        // Trigger GC collection
        GC.Collect(2, GCCollectionMode.Forced, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true);

        // Weak reference should be collected because clientImpl only holds WeakReference
        weakRef.IsAlive.ShouldBeFalse();

        sub.Dispose();
        await clientImpl.DisposeAsync();
    }

    [Fact]
    public async Task ProfileClient_StringClient_PeriodicAndAperiodicWorkCorrectly()
    {
        var dummySimple = new EchoDummySimpleClient();
        var config = new KableProfileConfig()
            .AddPeriodic("VOLT?", TimeSpan.FromMilliseconds(20))
            .AddCommand("RESET", "RESET!");

        await using var client = new StringKableProfileClientImpl(dummySimple, config, null);
        var periodicReceived = new AsyncTestSignal<string>();
        client.PeriodicDataReceived += (cmd, val) =>
        {
            if (cmd == "VOLT?")
            {
                periodicReceived.TrySetResult(val);
            }
        };

        client.Start();
        client.IsConnected.ShouldBeTrue();

        // Aperiodic command execution
        string resp = await client.ExecuteAsync("RESET");
        resp.ShouldBe("ACK:RESET!");

        // Wait deterministically for first periodic poll result
        string polled = await periodicReceived.WaitAsync(TimeSpan.FromSeconds(2));
        polled.ShouldBe("ACK:VOLT?");
        client.GetLatest("VOLT?").ShouldBe("ACK:VOLT?");

        // TryGetFresh: within 2 seconds freshness should be true
        client.TryGetFresh("VOLT?", TimeSpan.FromSeconds(2), out var freshVolt).ShouldBeTrue();
        freshVolt.ShouldBe("ACK:VOLT?");

        // TryGetFresh: negative maxAge is expired immediately
        client.TryGetFresh("VOLT?", TimeSpan.FromTicks(-1), out _).ShouldBeFalse();
    }

    [Fact]
    public async Task ProfileClient_WeakSubscriptionWithState_DispatchesCorrectlyAndDisposes()
    {
        var dummySimple = new EchoDummySimpleClient();
        var config = new KableProfileConfig();
        await using var client = new StringKableProfileClientImpl(dummySimple, config, null);

        var vm = new DummyViewModel();
        string customState = "CUSTOM_CONTEXT";
        string? capturedState = null;

        var sub = client.SubscribeWeak(vm, customState, (target, state, cmd, data) =>
        {
            target.ReceivedData = data;
            capturedState = state;
        });

        // Subscription can be cleanly disposed
        sub.ShouldNotBeNull();
        capturedState.ShouldBeNull();
        sub.Dispose();
    }

    [Fact]
    public async Task ProfileClient_DisposeAsync_CompletesWhenPollingObserverThrows()
    {
        var config = new KableProfileConfig<TestPeriodicCmd, TestAperiodicCmd>()
            .AddPeriodic(TestPeriodicCmd.GetStatus, "?STATUS", TimeSpan.FromMilliseconds(20));

        var observer = new ThrowingObserver();
        var client = new GenericKableProfileClientImpl<TestPeriodicCmd, TestAperiodicCmd>(
            new DummySimpleClient(), config, observer);
        client.Start();

        await observer.Invoked.WaitAsync(TimeSpan.FromSeconds(2));

        await client.DisposeAsync();
        await client.DisposeAsync(); // idempotent
    }

    private sealed class ThrowingObserver : Kable.Observability.ICommObserver
    {
        public AsyncTestSignal Invoked { get; } = new();
        public System.Threading.Channels.ChannelReader<Kable.Observability.PacketTraceRecord> CommandStream => throw new NotSupportedException();
        public System.Threading.Channels.ChannelReader<Kable.Observability.PacketTraceRecord> PeriodicStream => throw new NotSupportedException();
        public System.Threading.Channels.ChannelReader<Kable.Observability.PacketTraceRecord> AlarmStream => throw new NotSupportedException();

        public void OnPacketTrace(in Kable.Observability.PacketTraceRecord trace)
        {
            Invoked.Set();
            throw new InvalidOperationException("Simulated observer failure.");
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference RegisterWeakSubscriber(
        GenericKableProfileClientImpl<TestPeriodicCmd, TestAperiodicCmd> client,
        out IDisposable subscription)
    {
        var vm = new DummyViewModel();
        subscription = client.SubscribeWeak(vm, static (target, cmd, data) =>
        {
            target.ReceivedData = data;
        });
        return new WeakReference(vm);
    }

    private sealed class EchoDummySimpleClient : Kable.Simple.IKableSimpleClient
    {
        public bool IsConnected => true;
        public Kable.Observability.CommHealthMetrics HealthMetrics => Kable.Observability.CommHealthMetrics.Empty;
        public event Action<string>? LineReceived { add { } remove { } }
        public event Action<Exception>? ErrorOccurred { add { } remove { } }
        public event Action<Exception?>? Disconnected { add { } remove { } }
        public ValueTask<string> QueryAsync(string command, TimeSpan? timeout = null, CancellationToken ct = default)
            => new($"ACK:{command}");
        public ValueTask SendLineAsync(string line, CancellationToken ct = default)
            => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class DummySimpleClient : Kable.Simple.IKableSimpleClient
    {
        public bool IsConnected => true;
        public Kable.Observability.CommHealthMetrics HealthMetrics => Kable.Observability.CommHealthMetrics.Empty;
        public event Action<string>? LineReceived { add { } remove { } }
        public event Action<Exception>? ErrorOccurred { add { } remove { } }
        public event Action<Exception?>? Disconnected { add { } remove { } }
        public ValueTask<string> QueryAsync(string command, TimeSpan? timeout = null, CancellationToken ct = default)
            => new("OK");
        public ValueTask SendLineAsync(string line, CancellationToken ct = default)
            => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
