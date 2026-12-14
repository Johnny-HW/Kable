namespace Kable.OpcUa.Tests;

using System.Reflection;
using Common.Testing.Traits;
using Kable.OpcUa.Subscriptions;
using Kable.OpcUa.Tests.Subscriptions;
using Opc.Ua;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class OpcUaResilienceTests
{
    private static readonly string[] MissingNode = ["ns=2;s=missing"];

    [Fact]
    public void Options_DefaultsAndValidation_EnforceResilienceBounds()
    {
        var defaults = new OpcUaOptions();
        defaults.KeepAliveIntervalMs.ShouldBe(5000);
        defaults.MaxConsecutiveBadKeepAlives.ShouldBe(3);
        defaults.ReconnectInitialDelay.ShouldBe(TimeSpan.FromMilliseconds(500));
        defaults.ReconnectMaxDelay.ShouldBe(TimeSpan.FromSeconds(30));
        defaults.EnableAutoReconnect.ShouldBeTrue();
        defaults.TimeProvider.ShouldBeNull();

        Should.Throw<ArgumentOutOfRangeException>(() =>
            new OpcUaClientBridge(new OpcUaOptions { KeepAliveIntervalMs = 0 }));
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new OpcUaClientBridge(new OpcUaOptions { MaxConsecutiveBadKeepAlives = 0 }));
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new OpcUaClientBridge(new OpcUaOptions { ReconnectInitialDelay = TimeSpan.Zero }));
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new OpcUaClientBridge(new OpcUaOptions
            {
                ReconnectInitialDelay = TimeSpan.FromSeconds(5),
                ReconnectMaxDelay = TimeSpan.FromSeconds(2)
            }));
    }

    [Fact]
    public async Task KeepAlive_ConsecutiveBadThreshold_ResetsOnGoodAndTripsOnThreshold()
    {
        await using var server = await LocalOpcUaServer.OpenAsync();
        var clock = new TestTimeProvider();
        await using var bridge = new OpcUaClientBridge(new OpcUaOptions
        {
            EndpointUrl = server.Endpoint,
            SecurityMode = MessageSecurityMode.None,
            SecurityPolicyUri = SecurityPolicies.None,
            KeepAliveIntervalMs = 5000,
            MaxConsecutiveBadKeepAlives = 3,
            TimeProvider = clock
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await bridge.ConnectAsync(timeout.Token);
        bridge.IsConnected.ShouldBeTrue();

        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.ConsecutiveBadKeepAlives.ShouldBe(2);
        bridge.IsConnected.ShouldBeTrue();

        // A single healthy keepalive clears the consecutive failure streak.
        bridge.RecordKeepAliveStatus(isBad: false);
        bridge.ConsecutiveBadKeepAlives.ShouldBe(0);
        bridge.IsConnected.ShouldBeTrue();

        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.IsConnected.ShouldBeTrue();

        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.ConsecutiveBadKeepAlives.ShouldBe(3);
        bridge.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public void ComputeReconnectDelay_ValidAttempts_AppliesExponentialBackoffAndBoundedJitter()
    {
        var initial = TimeSpan.FromMilliseconds(500);
        var max = TimeSpan.FromSeconds(4);

        OpcUaClientBridge.ComputeReconnectDelay(0, initial, max, () => 0.0).ShouldBe(TimeSpan.FromMilliseconds(400));
        OpcUaClientBridge.ComputeReconnectDelay(0, initial, max, () => 1.0).ShouldBe(TimeSpan.FromMilliseconds(500));
        OpcUaClientBridge.ComputeReconnectDelay(1, initial, max, () => 0.0).ShouldBe(TimeSpan.FromMilliseconds(800));
        OpcUaClientBridge.ComputeReconnectDelay(1, initial, max, () => 1.0).ShouldBe(TimeSpan.FromMilliseconds(1000));
        OpcUaClientBridge.ComputeReconnectDelay(2, initial, max, () => 0.0).ShouldBe(TimeSpan.FromMilliseconds(1600));
        OpcUaClientBridge.ComputeReconnectDelay(2, initial, max, () => 1.0).ShouldBe(TimeSpan.FromMilliseconds(2000));
        OpcUaClientBridge.ComputeReconnectDelay(4, initial, max, () => 0.0).ShouldBe(TimeSpan.FromMilliseconds(3200));
        OpcUaClientBridge.ComputeReconnectDelay(4, initial, max, () => 1.0).ShouldBe(TimeSpan.FromMilliseconds(4000));

        for (int i = 0; i < 20; i++)
        {
            var jittered = OpcUaClientBridge.ComputeReconnectDelay(2, initial, max);
            jittered.ShouldBeInRange(TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
        }
    }

    [Fact]
    public async Task RecoveryLoop_WithFakeTimeProvider_UsesExponentialBackoffSchedule()
    {
        var clock = new TestTimeProvider();
        int attempts = 0;
        var attemptSignal = new SemaphoreSlim(0, 10);

        await using var bridge = new OpcUaClientBridge(new OpcUaOptions
        {
            EndpointUrl = "opc.tcp://127.0.0.1:4840",
            SecurityMode = MessageSecurityMode.None,
            SecurityPolicyUri = SecurityPolicies.None,
            KeepAliveIntervalMs = 5000,
            MaxConsecutiveBadKeepAlives = 1,
            ReconnectInitialDelay = TimeSpan.FromMilliseconds(500),
            ReconnectMaxDelay = TimeSpan.FromSeconds(2),
            EnableAutoReconnect = true,
            TimeProvider = clock
        });

        bridge.ConnectOverride = _ =>
        {
            attempts++;
            attemptSignal.Release();
            if (attempts == 1 || attempts >= 5)
            {
                return Task.CompletedTask;
            }

            throw new IOException("simulated endpoint outage");
        };

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await bridge.ConnectAsync(timeout.Token);
        attempts.ShouldBe(1);
        await attemptSignal.WaitAsync(timeout.Token);

        // Wait until the recovery loop parks on its healthy KeepAliveIntervalMs wait, then clear recorded delays.
        await WaitUntilAsync(() => clock.HasRecordedDelay(TimeSpan.FromMilliseconds(5000)), timeout.Token);
        clock.ClearRecordedDelays();

        // Trigger disconnect via KeepAlive threshold -> recovery loop wakes and schedules attempt 0 delay (<= 500ms).
        bridge.RecordKeepAliveStatus(isBad: true);
        await WaitUntilAsync(() => clock.RecordedDelays.Count >= 1, timeout.Token);

        // Advance through 500ms -> attempt 2 (fails), 1000ms -> attempt 3 (fails), 2000ms -> attempt 4 (fails), 2000ms (capped) -> attempt 5 (succeeds).
        clock.Advance(TimeSpan.FromMilliseconds(500));
        await attemptSignal.WaitAsync(timeout.Token);
        await WaitUntilAsync(() => clock.RecordedDelays.Count >= 2, timeout.Token);

        clock.Advance(TimeSpan.FromMilliseconds(1000));
        await attemptSignal.WaitAsync(timeout.Token);
        await WaitUntilAsync(() => clock.RecordedDelays.Count >= 3, timeout.Token);

        clock.Advance(TimeSpan.FromMilliseconds(2000));
        await attemptSignal.WaitAsync(timeout.Token);
        await WaitUntilAsync(() => clock.RecordedDelays.Count >= 4, timeout.Token);

        clock.Advance(TimeSpan.FromMilliseconds(2000));
        await attemptSignal.WaitAsync(timeout.Token);

        attempts.ShouldBe(5);
        clock.RecordedDelays[0].ShouldBeInRange(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(500));
        clock.RecordedDelays[1].ShouldBeInRange(TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(1000));
        clock.RecordedDelays[2].ShouldBeInRange(TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
        clock.RecordedDelays[3].ShouldBeInRange(TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
    }

    [Fact]
    public async Task SubscriptionFreeBridge_EnableAutoReconnect_RecoversWithoutSubscriptions()
    {
        var server = await LocalOpcUaServer.OpenAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await using var disabled = new OpcUaClientBridge(new OpcUaOptions
            {
                EndpointUrl = server.Endpoint,
                SecurityMode = MessageSecurityMode.None,
                SecurityPolicyUri = SecurityPolicies.None,
                EnableAutoReconnect = false
            });
            await disabled.ConnectAsync(timeout.Token);
            disabled.RecoveryTask.ShouldBeNull();

            await using var bridge = new OpcUaClientBridge(new OpcUaOptions
            {
                EndpointUrl = server.Endpoint,
                SecurityMode = MessageSecurityMode.None,
                SecurityPolicyUri = SecurityPolicies.None,
                KeepAliveIntervalMs = 200,
                MaxConsecutiveBadKeepAlives = 2,
                ReconnectInitialDelay = TimeSpan.FromMilliseconds(100),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(500),
                EnableAutoReconnect = true
            });

            await bridge.ConnectAsync(timeout.Token);
            (bridge.RecoveryTask is not null).ShouldBeTrue();
            (await bridge.ReadNodeValueAsync(server.Node, timeout.Token)).Value.ShouldBe(1);

            string endpoint = server.Endpoint;
            await server.DisposeAsync();
            await WaitUntilAsync(() => !bridge.IsConnected, timeout.Token);

            server = await LocalOpcUaServer.OpenAsync(endpoint);
            await WaitUntilAsync(() => bridge.IsConnected, timeout.Token);
            (await bridge.ReadNodeValueAsync(server.Node, timeout.Token)).Value.ShouldBe(1);
        }
        finally
        {
            await server.DisposeAsync();
        }
    }

    [Fact]
    public async Task ConnectAndRestore_PartialAttachFailure_RollsBackAttachedSubscriptions()
    {
        await using var server = await LocalOpcUaServer.OpenAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await using var bridge = new OpcUaClientBridge(new OpcUaOptions
        {
            EndpointUrl = server.Endpoint,
            SecurityMode = MessageSecurityMode.None,
            SecurityPolicyUri = SecurityPolicies.None,
            EnableAutoReconnect = false
        });

        await using var sub1 = await bridge.SubscribeAsync(new[] { server.Node }, ct: timeout.Token);
        await using var sub2 = await bridge.SubscribeAsync(new[] { server.Node }, ct: timeout.Token);

        // Replace sub2's node with an invalid node so the second AttachAsync fails during restore.
        var nodesField = typeof(OpcUaValueSubscription).GetField("_nodes", BindingFlags.Instance | BindingFlags.NonPublic)!;
        nodesField.SetValue(sub2, MissingNode);

        // Force a reconnect/restore pass.
        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.RecordKeepAliveStatus(isBad: true);

        await Should.ThrowAsync<InvalidOperationException>(() => bridge.ConnectAsync(timeout.Token));
        bridge.IsConnected.ShouldBeFalse();

        // Both subscriptions must be detached from any server subscription without completing their channels.
        var subField = typeof(OpcUaValueSubscription).GetField("_subscription", BindingFlags.Instance | BindingFlags.NonPublic)!;
        subField.GetValue(sub1).ShouldBeNull();
        subField.GetValue(sub2).ShouldBeNull();
        sub1.Values.Completion.IsCompleted.ShouldBeFalse();
        sub2.Values.Completion.IsCompleted.ShouldBeFalse();

        // Repair sub2 and verify restore succeeds cleanly for both subscriptions.
        nodesField.SetValue(sub2, new[] { server.Node });
        await bridge.ConnectAsync(timeout.Token);
        bridge.IsConnected.ShouldBeTrue();
        subField.GetValue(sub1).ShouldNotBeNull();
        subField.GetValue(sub2).ShouldNotBeNull();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        while (!condition())
        {
            await Task.Delay(20, ct);
        }
    }
}
