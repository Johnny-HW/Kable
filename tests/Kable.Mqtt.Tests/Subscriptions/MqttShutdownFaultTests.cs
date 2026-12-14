namespace Kable.Mqtt.Tests.Subscriptions;

using System.Reflection;
using Common.Testing.Traits;
using Kable.Mqtt.Subscriptions;
using MQTTnet.Client;
using MQTTnet.Packets;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class MqttShutdownFaultTests
{
    [Fact]
    public async Task DisposeAsync_FaultedRecovery_CompletesMessageChannelAndSharesFailure()
    {
        var subscriber = new MqttSubscriber(new MqttClientOptionsBuilder().WithTcpServer("localhost").Build(), Array.Empty<MqttTopicFilter>());
        var fault = new IOException("injected recovery fault");
        // Inject an SDK worker failure at its task boundary without adding a production test API.
        typeof(MqttSubscriber).GetField("_worker", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(subscriber, Task.FromException(fault));
        var first = subscriber.DisposeAsync().AsTask();
        var second = subscriber.DisposeAsync().AsTask();
        second.ShouldBeSameAs(first);
        var error = await Should.ThrowAsync<Exception>(() => first);
        error.ToString().ShouldContain("injected recovery fault");
        subscriber.Messages.Completion.IsCompleted.ShouldBeTrue();
        await subscriber.Messages.Completion;
    }
}
