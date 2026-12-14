namespace Kable.Mqtt.Tests.Subscriptions;

using Common.Testing.Traits;
using Kable.Mqtt.Subscriptions;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using MQTTnet.Server;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class MqttSubscriberTests
{
    [Fact]
    public async Task MqttSubscriber_FilterQosReconnectAndUnsubscribe_UsesRealBroker()
    {
        var factory = new MqttFactory();
        var (broker, port) = await MqttTelemetryTests.StartBrokerOnDynamicPortAsync(factory);
        using var brokerScope = broker;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            var options = new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).WithClientId("kable-sub").WithCleanSession().Build();
            await using var subscriber = new MqttSubscriber(options, new[]
            {
                new MqttTopicFilterBuilder().WithTopic("device/+/state").WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build()
            }, capacity: 2, retryDelay: TimeSpan.FromMilliseconds(50));
            await subscriber.StartAsync(timeout.Token);

            using var publisher = factory.CreateMqttClient();
            var pubOptions = new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build();
            await publisher.ConnectAsync(pubOptions, timeout.Token);

            await Publish("ignore/topic", 1);
            await Publish("device/a/state", 42);
            var message = await subscriber.Messages.ReadAsync(timeout.Token);
            message.Topic.ShouldBe("device/a/state");
            message.Payload.ToArray().ShouldBe(new byte[] { 42 });
            message.Qos.ShouldBe(MqttQualityOfServiceLevel.AtLeastOnce);

            await broker.StopAsync();
            await WaitUntil(() => !subscriber.IsConnected);
            await broker.StartAsync();
            await WaitUntil(() => subscriber.IsConnected);
            await publisher.ConnectAsync(pubOptions, timeout.Token);
            await Publish("device/b/state", 99);
            (await subscriber.Messages.ReadAsync(timeout.Token)).Payload.Span[0].ShouldBe((byte)99);
            await subscriber.UnsubscribeAsync("device/+/state", timeout.Token);
            await Publish("device/a/state", 88);
            await subscriber.DisposeAsync();
            subscriber.Messages.TryRead(out _).ShouldBeFalse();
            subscriber.Messages.Completion.IsCompleted.ShouldBeTrue();

            async Task Publish(string topic, byte value) => await publisher.PublishAsync(new MqttApplicationMessageBuilder()
                .WithTopic(topic).WithPayload(new byte[] { value }).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build(), timeout.Token);
            async Task WaitUntil(Func<bool> condition)
            {
                while (!condition()) await Task.Delay(20, timeout.Token);
            }
        }
        finally
        {
            if (broker.IsStarted) await broker.StopAsync();
        }
    }

    [Fact]
    public async Task MqttSubscriber_SaturatedConsumer_IsBoundedAndCountsDrops()
    {
        var factory = new MqttFactory();
        var (broker, port) = await MqttTelemetryTests.StartBrokerOnDynamicPortAsync(factory);
        using var brokerScope = broker;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        try
        {
            await using var subscriber = new MqttSubscriber(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build(),
                new[] { new MqttTopicFilterBuilder().WithTopic("load/#").Build() }, capacity: 2);
            await subscriber.StartAsync(timeout.Token);
            using var publisher = factory.CreateMqttClient();
            await publisher.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port).Build(), timeout.Token);
            for (int i = 0; i < 20; i++) await publisher.PublishAsync(new MqttApplicationMessageBuilder().WithTopic("load/a")
                .WithPayload(new byte[] { (byte)i }).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build(), timeout.Token);
            while (subscriber.ReceivedMessages < 20) await Task.Delay(10, timeout.Token);
            subscriber.DroppedMessages.ShouldBe(18);
            subscriber.Messages.Count.ShouldBe(2);
            await subscriber.DisposeAsync();
        }
        finally
        {
            if (broker.IsStarted) await broker.StopAsync();
        }
    }
}
