namespace Kable.Mqtt.Tests;

using System.Text;
using System.Text.Json;
using Kable.Mqtt.Outbox;
using Kable.Mqtt.Telemetry;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using Xunit;

public sealed class MqttOutboxLwtTests
{
    private static readonly byte[] WillOnlinePayload = Encoding.UTF8.GetBytes("{\"status\":\"offline\"}");

    [Fact]
    public void Options_DefaultsAndValidation_EnforceOutboxAndReconnectBounds()
    {
        var defaults = new MqttOptions();
        Assert.Null(defaults.WillTopic);
        Assert.Null(defaults.WillPayload);
        Assert.Equal(MqttQualityOfServiceLevel.AtMostOnce, defaults.WillQos);
        Assert.False(defaults.WillRetain);
        Assert.Equal(0, defaults.OutboxCapacity);
        Assert.Equal(MqttOutboxFullMode.DropOldest, defaults.OutboxFullMode);
        Assert.True(defaults.EnableAutoReconnect);
        Assert.Equal(TimeSpan.FromMilliseconds(500), defaults.ReconnectInitialDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), defaults.ReconnectMaxDelay);
        Assert.Null(defaults.TimeProvider);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MqttTelemetryPublisher(new FakeMqttClient(), Options.Create(new MqttOptions { OutboxCapacity = -1 })));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MqttTelemetryPublisher(new FakeMqttClient(), Options.Create(new MqttOptions { ReconnectInitialDelay = TimeSpan.Zero })));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MqttTelemetryPublisher(new FakeMqttClient(), Options.Create(new MqttOptions
            {
                ReconnectInitialDelay = TimeSpan.FromSeconds(5),
                ReconnectMaxDelay = TimeSpan.FromSeconds(2)
            })));
        Assert.Throws<ArgumentException>(() =>
            MqttTelemetryPublisher.BuildClientOptions(new MqttOptions { WillTopic = "bad/+/will" }));
        Assert.Throws<ArgumentException>(() =>
            MqttTelemetryPublisher.BuildClientOptions(new MqttOptions { WillTopic = "   " }));
    }

    [Fact]
    public void BuildClientOptions_MapsLastWillAndTestamentSettings()
    {
        var withoutWill = MqttTelemetryPublisher.BuildClientOptions(new MqttOptions());
        Assert.Null(withoutWill.WillTopic);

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

        Assert.Equal("devices/plc-edge-1/lwt", withWill.WillTopic);
        Assert.Equal(WillOnlinePayload, withWill.WillPayload);
        Assert.Equal(MqttQualityOfServiceLevel.ExactlyOnce, withWill.WillQualityOfServiceLevel);
        Assert.True(withWill.WillRetain);
    }

    [Fact]
    public async Task OfflineOutbox_DropOldestAndRejectNew_TrackDropsAndDrainFifo()
    {
        var dropOldest = new MqttOfflineOutbox(capacity: 3, MqttOutboxFullMode.DropOldest);
        for (int i = 1; i <= 5; i++)
        {
            Assert.True(dropOldest.TryEnqueue(BuildMsg($"t/{i}")));
        }

        Assert.Equal(3, dropOldest.Count);
        Assert.Equal(2, dropOldest.DroppedFromOutbox);

        var drained = new List<string>();
        int count = await dropOldest.DrainAsync((msg, _) =>
        {
            drained.Add(msg.Topic);
            return Task.CompletedTask;
        });

        Assert.Equal(3, count);
        Assert.Equal(0, dropOldest.Count);
        Assert.Equal(["t/3", "t/4", "t/5"], drained);

        var rejectNew = new MqttOfflineOutbox(capacity: 3, MqttOutboxFullMode.RejectNew);
        Assert.True(rejectNew.TryEnqueue(BuildMsg("r/1")));
        Assert.True(rejectNew.TryEnqueue(BuildMsg("r/2")));
        Assert.True(rejectNew.TryEnqueue(BuildMsg("r/3")));
        Assert.False(rejectNew.TryEnqueue(BuildMsg("r/4")));
        Assert.False(rejectNew.TryEnqueue(BuildMsg("r/5")));
        Assert.Equal(3, rejectNew.Count);
        Assert.Equal(2, rejectNew.DroppedFromOutbox);

        var rejectDrained = new List<string>();
        int call = 0;
        await Assert.ThrowsAsync<IOException>(() => rejectNew.DrainAsync((msg, _) =>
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
        Assert.Equal(["r/1"], rejectDrained);
        Assert.Equal(2, rejectNew.Count);
        await rejectNew.DrainAsync((msg, _) =>
        {
            rejectDrained.Add(msg.Topic);
            return Task.CompletedTask;
        });
        Assert.Equal(["r/1", "r/2", "r/3"], rejectDrained);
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

        Assert.Equal(3, dropPublisher.OutboxCount);
        Assert.Equal(2, dropPublisher.DroppedFromOutbox);
        Assert.Equal(0, dropPublisher.DroppedWhileDisconnected);

        await dropPublisher.StartAsync();
        Assert.Equal(0, dropPublisher.OutboxCount);
        var flushed = client.PublishedMessages.Select(m => JsonDocument.Parse(m.PayloadSegment).RootElement.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(["m3", "m4", "m5"], flushed);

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

        Assert.Equal(2, rejectPublisher.OutboxCount);
        Assert.Equal(1, rejectPublisher.DroppedFromOutbox);

        await rejectPublisher.StartAsync();
        Assert.Equal(["kable/telemetry/raw/1", "kable/telemetry/raw/2"], rejectClient.PublishedMessages.Select(m => m.Topic).ToArray());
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
        Assert.Equal(1, attempts);

        await client.SimulateDropAsync();
        await WaitUntilAsync(() => clock.RecordedDelays.Count >= 1, timeout.Token);

        await publisher.PublishRawAsync("seq/1", new byte[] { 10 }, MqttQualityOfServiceLevel.AtLeastOnce, timeout.Token);
        await publisher.PublishRawAsync("seq/2", new byte[] { 20 }, MqttQualityOfServiceLevel.AtLeastOnce, timeout.Token);
        Assert.Equal(2, publisher.OutboxCount);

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
        await WaitUntilAsync(() => publisher.IsConnected && publisher.OutboxCount == 0, timeout.Token);

        Assert.Equal(5, attempts);
        Assert.InRange(clock.RecordedDelays[0], TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(500));
        Assert.InRange(clock.RecordedDelays[1], TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(1000));
        Assert.InRange(clock.RecordedDelays[2], TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
        Assert.InRange(clock.RecordedDelays[3], TimeSpan.FromMilliseconds(1600), TimeSpan.FromMilliseconds(2000));
        Assert.Equal(["kable/telemetry/seq/1", "kable/telemetry/seq/2"], client.PublishedMessages.Select(m => m.Topic).ToArray());
    }

    private static MqttApplicationMessage BuildMsg(string topic) =>
        new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload([1]).Build();

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        while (!condition())
        {
            await Task.Delay(20, ct);
        }
    }
}
