namespace Kable.OpcUa.Tests;

using System.Reflection;
using Kable.OpcUa.Subscriptions;
using Kable.OpcUa.Tests.Subscriptions;
using Opc.Ua;
using Xunit;

public sealed class OpcUaResilienceTests
{
    private static readonly string[] MissingNode = ["ns=2;s=missing"];
    [Fact]
    public void Options_DefaultsAndValidation_EnforceResilienceBounds()
    {
        var defaults = new OpcUaOptions();
        Assert.Equal(5000, defaults.KeepAliveIntervalMs);
        Assert.Equal(3, defaults.MaxConsecutiveBadKeepAlives);
        Assert.Equal(TimeSpan.FromMilliseconds(500), defaults.ReconnectInitialDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), defaults.ReconnectMaxDelay);
        Assert.True(defaults.EnableAutoReconnect);
        Assert.Null(defaults.TimeProvider);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OpcUaClientBridge(new OpcUaOptions { KeepAliveIntervalMs = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OpcUaClientBridge(new OpcUaOptions { MaxConsecutiveBadKeepAlives = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OpcUaClientBridge(new OpcUaOptions { ReconnectInitialDelay = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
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
        Assert.True(bridge.IsConnected);

        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.RecordKeepAliveStatus(isBad: true);
        Assert.Equal(2, bridge.ConsecutiveBadKeepAlives);
        Assert.True(bridge.IsConnected);

        // A single healthy keepalive clears the consecutive failure streak.
        bridge.RecordKeepAliveStatus(isBad: false);
        Assert.Equal(0, bridge.ConsecutiveBadKeepAlives);
        Assert.True(bridge.IsConnected);

        bridge.RecordKeepAliveStatus(isBad: true);
        bridge.RecordKeepAliveStatus(isBad: true);
        Assert.True(bridge.IsConnected);

        bridge.RecordKeepAliveStatus(isBad: true);
        Assert.Equal(3, bridge.ConsecutiveBadKeepAlives);
        Assert.False(bridge.IsConnected);
    }

    [Fact]
    public void ComputeReconnectDelay_AppliesExponentialBackoffAndBoundedJitter()
    {
        var initial = TimeSpan.FromMilliseconds(500);
        var max = TimeSpan.FromSeconds(4);

        Assert.Equal(TimeSpan.FromMilliseconds(400), OpcUaClientBridge.ComputeReconnectDelay(0, initial, max, () => 0.0));
        Assert.Equal(TimeSpan.FromMilliseconds(500), OpcUaClientBridge.ComputeReconnectDelay(0, initial, max, () => 1.0));
        Assert.Equal(TimeSpan.FromMilliseconds(800), OpcUaClientBridge.ComputeReconnectDelay(1, initial, max, () => 0.0));
        Assert.Equal(TimeSpan.FromMilliseconds(1000), OpcUaClientBridge.ComputeReconnectDelay(1, initial, max, () => 1.0));
        Assert.Equal(TimeSpan.FromMilliseconds(1600), OpcUaClientBridge.ComputeReconnectDelay(2, initial, max, () => 0.0));
        Assert.Equal(TimeSpan.FromMilliseconds(2000), OpcUaClientBridge.ComputeReconnectDelay(2, initial, max, () => 1.0));
        Assert.Equal(TimeSpan.FromMilliseconds(3200), OpcUaClientBridge.ComputeReconnectDelay(4, initial, max, () => 0.0));
        Assert.Equal(TimeSpan.FromMilliseconds(4000), OpcUaClientBridge.ComputeReconnectDelay(4, initial, max, () => 1.0));

        for (int i = 0; i < 20; i++)
        {
            var jittered = OpcUaClientBridge.ComputeReconnectDelay(2, initial, max);
            Assert.InRange(jittered, TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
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
        Assert.Equal(1, attempts);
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

        Assert.Equal(5, attempts);
        Assert.InRange(clock.RecordedDelays[0], TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(500));
        Assert.InRange(clock.RecordedDelays[1], TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(1000));
        Assert.InRange(clock.RecordedDelays[2], TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
        Assert.InRange(clock.RecordedDelays[3], TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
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
            Assert.Null(disabled.RecoveryTask);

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
            Assert.NotNull(bridge.RecoveryTask);
            Assert.Equal(1, (await bridge.ReadNodeValueAsync(server.Node, timeout.Token)).Value);

            string endpoint = server.Endpoint;
            await server.DisposeAsync();
            await WaitUntilAsync(() => !bridge.IsConnected, timeout.Token);

            server = await LocalOpcUaServer.OpenAsync(endpoint);
            await WaitUntilAsync(() => bridge.IsConnected, timeout.Token);
            Assert.Equal(1, (await bridge.ReadNodeValueAsync(server.Node, timeout.Token)).Value);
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

        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.ConnectAsync(timeout.Token));
        Assert.False(bridge.IsConnected);

        // Both subscriptions must be detached from any server subscription without completing their channels.
        var subField = typeof(OpcUaValueSubscription).GetField("_subscription", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Null(subField.GetValue(sub1));
        Assert.Null(subField.GetValue(sub2));
        Assert.False(sub1.Values.Completion.IsCompleted);
        Assert.False(sub2.Values.Completion.IsCompleted);

        // Repair sub2 and verify restore succeeds cleanly for both subscriptions.
        nodesField.SetValue(sub2, new[] { server.Node });
        await bridge.ConnectAsync(timeout.Token);
        Assert.True(bridge.IsConnected);
        Assert.NotNull(subField.GetValue(sub1));
        Assert.NotNull(subField.GetValue(sub2));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        while (!condition())
        {
            await Task.Delay(20, ct);
        }
    }
}
