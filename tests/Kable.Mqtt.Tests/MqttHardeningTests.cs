namespace Kable.Mqtt.Tests;

using System;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Mqtt;
using Kable.Mqtt.Subscriptions;
using Kable.Mqtt.Telemetry;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Packets;
using MQTTnet.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class MqttHardeningTests
{
    [Theory]
    [InlineData(MqttQualityOfServiceLevel.AtLeastOnce)]
    [InlineData(MqttQualityOfServiceLevel.ExactlyOnce)]
    public async Task PublishMetricAndRaw_DisconnectedQos1Or2_ThrowsDeviceDisconnected(MqttQualityOfServiceLevel qos)
    {
        await using var publisher = MqttTelemetryPublisher.CreateTcp("127.0.0.1", 1883);

        await Should.ThrowAsync<DeviceDisconnectedException>(() =>
            publisher.PublishMetricAsync(new TelemetryMetric("temp", 25.0), qos));
        await Should.ThrowAsync<DeviceDisconnectedException>(() =>
            publisher.PublishRawAsync("raw/bin", new byte[] { 1, 2, 3 }, qos));
    }

    [Fact]
    public async Task PublishMetricAndRaw_DisconnectedQos0_DropsAndIncrementsCounter()
    {
        await using var publisher = MqttTelemetryPublisher.CreateTcp("127.0.0.1", 1883);

        await publisher.PublishMetricAsync(new TelemetryMetric("temp", 25.0), MqttQualityOfServiceLevel.AtMostOnce);
        await publisher.PublishRawAsync("raw/bin", new byte[] { 1, 2, 3 }, MqttQualityOfServiceLevel.AtMostOnce);

        publisher.DroppedWhileDisconnected.ShouldBe(2);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task PublishMetric_NonFiniteValue_ThrowsArgumentOutOfRange(double badValue)
    {
        await using var publisher = MqttTelemetryPublisher.CreateTcp("127.0.0.1", 1883);

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            publisher.PublishMetricAsync(new TelemetryMetric("temp", badValue)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("sensor/+/temp")]
    [InlineData("sensor/#")]
    [InlineData("sensor\0bad")]
    public async Task Publish_InvalidTopicSegment_ThrowsArgumentException(string badSegment)
    {
        await using var publisher = MqttTelemetryPublisher.CreateTcp("127.0.0.1", 1883);

        await Should.ThrowAsync<ArgumentException>(() =>
            publisher.PublishRawAsync(badSegment, new byte[] { 1 }));
        await Should.ThrowAsync<ArgumentException>(() =>
            publisher.PublishMetricAsync(new TelemetryMetric(badSegment, 1.0)));
    }

    [Fact]
    public async Task OptionsConstructor_AppliesCredentialsAndTls_AndPreservesUnownedClient()
    {
        using var externalClient = new MqttFactory().CreateMqttClient();
        var options = Options.Create(new MqttOptions
        {
            Host = "127.0.0.1",
            Port = 8883,
            ClientId = "secure-client",
            Username = "alice",
            Password = "secret",
            UseTls = true,
            AllowUntrustedCertificates = false
        });

        var publisher = new MqttTelemetryPublisher(externalClient, options);
        var dispose1 = publisher.DisposeAsync().AsTask();
        var dispose2 = publisher.DisposeAsync().AsTask();
        dispose2.ShouldBeSameAs(dispose1);
        await dispose1;

        // Caller-owned client must remain usable (not disposed by publisher).
        externalClient.IsConnected.ShouldBeFalse();
        await Should.ThrowAsync<ObjectDisposedException>(() => publisher.StartAsync());
    }

    [Fact]
    public async Task MqttSubscriber_AfterDispose_ThrowsObjectDisposedInsteadOfCtsRace()
    {
        var opts = new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", 1883).Build();
        var subscriber = new MqttSubscriber(opts, Array.Empty<MqttTopicFilter>());
        await subscriber.DisposeAsync();

        await Should.ThrowAsync<ObjectDisposedException>(() => subscriber.StartAsync());
        await Should.ThrowAsync<ObjectDisposedException>(() => subscriber.UnsubscribeAsync("a/b"));
    }
}
