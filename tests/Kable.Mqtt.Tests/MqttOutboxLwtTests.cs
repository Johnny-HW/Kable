namespace Kable.Mqtt.Tests;

using System.Text;
using System.Text.Json;
using Common.Testing.Traits;
using Kable.Mqtt.Outbox;
using Kable.Mqtt.Telemetry;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class MqttOutboxLwtTests
{
    private static readonly byte[] WillOnlinePayload = Encoding.UTF8.GetBytes("{\"status\":\"offline\"}");

    [Fact]
    public void Options_DefaultsAndValidation_EnforceOutboxAndReconnectBounds()
    {
        var defaults = new MqttOptions();
        defaults.WillTopic.ShouldBeNull();
        defaults.WillPayload.ShouldBeNull();
        defaults.WillQos.ShouldBe(MqttQualityOfServiceLevel.AtMostOnce);
        defaults.WillRetain.ShouldBeFalse();
        defaults.OutboxCapacity.ShouldBe(0);
        defaults.OutboxFullMode.ShouldBe(MqttOutboxFullMode.DropOldest);
        defaults.EnableAutoReconnect.ShouldBeTrue();
        defaults.ReconnectInitialDelay.ShouldBe(TimeSpan.FromMilliseconds(500));
        defaults.ReconnectMaxDelay.ShouldBe(TimeSpan.FromSeconds(30));
        defaults.TimeProvider.ShouldBeNull();

        Should.Throw<ArgumentOutOfRangeException>(() =>
            new MqttTelemetryPublisher(new FakeMqttClient(), Options.Create(new MqttOptions { OutboxCapacity = -1 })));
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new MqttTelemetryPublisher(new FakeMqttClient(), Options.Create(new MqttOptions { ReconnectInitialDelay = TimeSpan.Zero })));
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new MqttTelemetryPublisher(new FakeMqttClient(), Options.Create(new MqttOptions
            {
                ReconnectInitialDelay = TimeSpan.FromSeconds(5),
                ReconnectMaxDelay = TimeSpan.FromSeconds(2)
            })));
        Should.Throw<ArgumentException>(() =>
            MqttTelemetryPublisher.BuildClientOptions(new MqttOptions { WillTopic = "bad/+/will" }));
        Should.Throw<ArgumentException>(() =>
            MqttTelemetryPublisher.BuildClientOptions(new MqttOptions { WillTopic = "   " }));
    }

    [Fact]
    public void BuildClientOptions_WithWillSettings_MapsLastWillAndTestament()
    {
        var withoutWill = MqttTelemetryPublisher.BuildClientOptions(new MqttOptions());
        withoutWill.WillTopic.ShouldBeNull();

        var withWill = MqttTelemetryPublisher.BuildClientOptions(new MqttOptions
        {
            Host = "broker.local",
            Port = 8883,
            ClientId = "plc-edge-1",
            WillTopic = "devices/plc-edge-1/lwt",
            WillPayload = WillOnlinePayload,
            WillQos = MqttQualityOfServiceLevel.ExactlyOnce,
            WillRetain = true
        });

        withWill.WillTopic.ShouldBe("devices/plc-edge-1/lwt");
        withWill.WillPayload.ShouldBe(WillOnlinePayload);
        withWill.WillQualityOfServiceLevel.ShouldBe(MqttQualityOfServiceLevel.ExactlyOnce);
        withWill.WillRetain.ShouldBeTrue();
    }

    [Fact]
    public async Task OfflineOutbox_DropOldestAndRejectNew_TrackDropsAndDrainFifo()
    {
        var dropOldest = new MqttOfflineOutbox(capacity: 3, MqttOutboxFullMode.DropOldest);
        for (int i = 1; i <= 5; i++)
        {
            dropOldest.TryEnqueue(BuildMsg($"t/{i}")).ShouldBeTrue();
        }

        dropOldest.Count.ShouldBe(3);
        dropOldest.DroppedFromOutbox.ShouldBe(2);

        var drained = new List<string>();
        int count = await dropOldest.DrainAsync((msg, _) =>
        {
            drained.Add(msg.Topic);
            return Task.CompletedTask;
        });

        count.ShouldBe(3);
        dropOldest.Count.ShouldBe(0);
        drained.ShouldBe(["t/3", "t/4", "t/5"]);

        var rejectNew = new MqttOfflineOutbox(capacity: 3, MqttOutboxFullMode.RejectNew);
        rejectNew.TryEnqueue(BuildMsg("r/1")).ShouldBeTrue();
        rejectNew.TryEnqueue(BuildMsg("r/2")).ShouldBeTrue();
        rejectNew.TryEnqueue(BuildMsg("r/3")).ShouldBeTrue();
        rejectNew.TryEnqueue(BuildMsg("r/4")).ShouldBeFalse();
        rejectNew.TryEnqueue(BuildMsg("r/5")).ShouldBeFalse();
        rejectNew.Count.ShouldBe(3);
        rejectNew.DroppedFromOutbox.ShouldBe(2);

        var rejectDrained = new List<string>();
        int call = 0;
        await Should.ThrowAsync<IOException>(() => rejectNew.DrainAsync((msg, _) =>
        {
            call++;
            if (call == 2)
            {
                throw new IOException("mid-drain drop");
            }
            rejectDrained.Add(msg.Topic);
            return Task.CompletedTask;
        }));

        // First item succeeded and drained; items 2 and 3 remain in FIFO order.
        rejectDrained.ShouldBe(["r/1"]);
        rejectNew.Count.ShouldBe(2);
        await rejectNew.DrainAsync((msg, _) =>
        {
            rejectDrained.Add(msg.Topic);
            return Task.CompletedTask;
        });
        rejectDrained.ShouldBe(["r/1", "r/2", "r/3"]);
    }

    [Fact]
    public async Task Publisher_OutboxOverflowModes_BufferOfflineAndFlushInFifoOrderOnReconnect()
    {
        var client = new FakeMqttClient();
        await using var dropPublisher = new MqttTelemetryPublisher(client, Options.Create(new MqttOptions
        {
            OutboxCapacity = 3,
            OutboxFullMode = MqttOutboxFullMode.DropOldest,
            EnableAutoReconnect = false
        }));

        for (int i = 1; i <= 5; i++)
        {
            await dropPublisher.PublishMetricAsync(
                new TelemetryMetric($"m{i}", i),
                i % 2 == 0 ? MqttQualityOfServiceLevel.AtLeastOnce : MqttQualityOfServiceLevel.AtMostOnce);
        }

        dropPublisher.OutboxCount.ShouldBe(3);
        dropPublisher.DroppedFromOutbox.ShouldBe(2);
        dropPublisher.DroppedWhileDisconnected.ShouldBe(0);

        await dropPublisher.StartAsync();
        dropPublisher.OutboxCount.ShouldBe(0);
        var flushed = client.PublishedMessages.Select(m => JsonDocument.Parse(m.PayloadSegment).RootElement.GetProperty("name").GetString()!).ToArray();
        flushed.ShouldBe(["m3", "m4", "m5"]);

        var rejectClient = new FakeMqttClient();
        await using var rejectPublisher = new MqttTelemetryPublisher(rejectClient, Options.Create(new MqttOptions
        {
            OutboxCapacity = 2,
            OutboxFullMode = MqttOutboxFullMode.RejectNew,
            EnableAutoReconnect = false
        }));

        await rejectPublisher.PublishRawAsync("raw/1", new byte[] { 1 }, MqttQualityOfServiceLevel.AtLeastOnce);
        await rejectPublisher.PublishRawAsync("raw/2", new byte[] { 2 }, MqttQualityOfServiceLevel.AtLeastOnce);
        await rejectPublisher.PublishRawAsync("raw/3", new byte[] { 3 }, MqttQualityOfServiceLevel.AtLeastOnce);

        rejectPublisher.OutboxCount.ShouldBe(2);
        rejectPublisher.DroppedFromOutbox.ShouldBe(1);

        await rejectPublisher.StartAsync();
        rejectClient.PublishedMessages.Select(m => m.Topic).ToArray().ShouldBe(["kable/telemetry/raw/1", "kable/telemetry/raw/2"]);
    }

    [Fact]
    public async Task Publisher_ReconnectLoop_UsesExponentialBackoffAndFlushesOutbox()
    {
        var clock = new TestTimeProvider();
        int attempts = 0;
        var attemptSignal = new SemaphoreSlim(0, 10);
        var client = new FakeMqttClient
        {
            OnConnectAsync = (_, _) =>
            {
                attempts++;
                attemptSignal.Release();
                if (attempts == 1 || attempts >= 5)
                {
                    return Task.FromResult(new MqttClientConnectResult());
                }

                throw new IOException("broker unavailable");
            }
        };

        await using var publisher = new MqttTelemetryPublisher(client, Options.Create(new MqttOptions
        {
            OutboxCapacity = 10,
            OutboxFullMode = MqttOutboxFullMode.DropOldest,
            EnableAutoReconnect = true,
            ReconnectInitialDelay = TimeSpan.FromMilliseconds(500),
            ReconnectMaxDelay = TimeSpan.FromSeconds(2),
            TimeProvider = clock
        }));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await publisher.StartAsync(timeout.Token);
        await attemptSignal.WaitAsync(timeout.Token);
        attempts.ShouldBe(1);

        await client.SimulateDropAsync();
        await clock.WaitForDelayCountAsync(1, timeout.Token);

        await publisher.PublishRawAsync("seq/1", new byte[] { 10 }, MqttQualityOfServiceLevel.AtLeastOnce, timeout.Token);
        await publisher.PublishRawAsync("seq/2", new byte[] { 20 }, MqttQualityOfServiceLevel.AtLeastOnce, timeout.Token);
        publisher.OutboxCount.ShouldBe(2);

        clock.Advance(TimeSpan.FromMilliseconds(500));
        await attemptSignal.WaitAsync(timeout.Token);
        await clock.WaitForDelayCountAsync(2, timeout.Token);

        clock.Advance(TimeSpan.FromMilliseconds(1000));
        await attemptSignal.WaitAsync(timeout.Token);
        await clock.WaitForDelayCountAsync(3, timeout.Token);

        clock.Advance(TimeSpan.FromMilliseconds(2000));
        await attemptSignal.WaitAsync(timeout.Token);
        await clock.WaitForDelayCountAsync(4, timeout.Token);

        clock.Advance(TimeSpan.FromMilliseconds(2000));
        await attemptSignal.WaitAsync(timeout.Token);
        while (!(publisher.IsConnected && publisher.OutboxCount == 0))
        {
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }

        attempts.ShouldBe(5);
        clock.RecordedDelays[0].ShouldBeInRange(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(500));
        clock.RecordedDelays[1].ShouldBeInRange(TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(1000));
        clock.RecordedDelays[2].ShouldBeInRange(TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
        clock.RecordedDelays[3].ShouldBeInRange(TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
        client.PublishedMessages.Select(m => m.Topic).ToArray().ShouldBe(["kable/telemetry/seq/1", "kable/telemetry/seq/2"]);
    }

    private static MqttApplicationMessage BuildMsg(string topic) =>
        new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload([1]).Build();
}
