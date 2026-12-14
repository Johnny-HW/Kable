namespace Kable.OpcUa.Tests.Subscriptions;

using Common.Testing.Traits;
using Kable.OpcUa.Subscriptions;
using Opc.Ua;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class OpcUaSubscriptionLifecycleTests
{
    [Fact]
    public async Task SubscribeAndWrite_InvalidNodesCancellationAndBoundedQueue_BehaveAsExpected()
    {
        await using var server = await LocalOpcUaServer.OpenAsync();
#pragma warning disable CS0618
        await using var bridge = new OpcUaClientBridge(server.Endpoint);
#pragma warning restore CS0618
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await bridge.ConnectAsync(timeout.Token);
        await Should.ThrowAsync<InvalidOperationException>(() => bridge.SubscribeAsync(new[] { "ns=2;s=missing" }, ct: timeout.Token));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => bridge.ReadNodesAsync(new[] { server.Node }, canceled.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => bridge.SubscribeAsync(new[] { server.Node }, ct: canceled.Token));
        await using var subscription = await bridge.SubscribeAsync(new[] { server.Node }, new OpcUaSubscriptionOptions
        { Capacity = 1, SamplingIntervalMs = 10, PublishingIntervalMs = 20 }, timeout.Token);
        while (!subscription.Values.TryPeek(out _)) await Task.Delay(20, timeout.Token);
        for (int i = 2; i <= 8; i++)
        {
            await bridge.WriteNodeValueAsync(server.Node, i, timeout.Token);
            await Task.Delay(100, timeout.Token);
        }
        while (subscription.DroppedValues == 0) await Task.Delay(20, timeout.Token);
        subscription.Values.Count.ShouldBe(1);
        var statuses = await bridge.WriteNodesAsync(new[]
        {
            new KeyValuePair<string, object>(server.Node, 100),
            new KeyValuePair<string, object>("ns=2;s=missing", 100)
        }, timeout.Token);
        statuses[0].ShouldBe(StatusCodes.Good);
        StatusCode.IsBad(statuses[1]).ShouldBeTrue();
        await bridge.DisposeAsync();
        while (subscription.Values.TryRead(out _)) { }
        await subscription.Values.Completion.WaitAsync(timeout.Token);
        bridge.IsConnected.ShouldBeFalse();
    }
}
