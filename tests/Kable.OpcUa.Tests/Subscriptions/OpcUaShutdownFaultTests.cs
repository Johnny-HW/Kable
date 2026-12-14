namespace Kable.OpcUa.Tests.Subscriptions;

using System.Reflection;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class OpcUaShutdownFaultTests
{
    [Fact]
    public async Task DisposeAsync_FaultedRecovery_ClosesSubscriptionSessionAndIdentity()
    {
        await using var server = await LocalOpcUaServer.OpenAsync();
#pragma warning disable CS0618
        var bridge = new OpcUaClientBridge(server.Endpoint);
#pragma warning restore CS0618
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var subscription = await bridge.SubscribeAsync(new[] { server.Node }, ct: timeout.Token);
        var recoveryField = Field("_recovery");
        var running = (Task)recoveryField.GetValue(bridge)!;
        // Inject a fault only at the task boundary; let the real worker finish on cancellation.
        recoveryField.SetValue(bridge, Task.FromException(new IOException("injected recovery fault")));
        var credentials = new byte[] { 1, 2, 3 };
        Field("_credentialBytes").SetValue(bridge, credentials);
        var disposal = bridge.DisposeAsync().AsTask();
        bridge.DisposeAsync().AsTask().ShouldBeSameAs(disposal);
        var error = await Should.ThrowAsync<Exception>(() => disposal);
        await running.WaitAsync(timeout.Token);
        error.ToString().ShouldContain("injected recovery fault");
        while (subscription.Values.TryRead(out _)) { }
        subscription.Values.Completion.IsCompleted.ShouldBeTrue();
        await subscription.Values.Completion;
        Field("_session").GetValue(bridge).ShouldBeNull();
        Field("_identity").GetValue(bridge).ShouldBeNull();
        credentials.ShouldBe(new byte[3]);
        await subscription.DisposeAsync();
    }

    private static FieldInfo Field(string name) => typeof(OpcUaClientBridge).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
}
