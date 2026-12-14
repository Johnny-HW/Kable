namespace Kable.Observability.OpenTelemetry.Tests;

using System;
using System.Diagnostics.Metrics;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Observability;
using Kable.Observability.OpenTelemetry;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class KableMetricsCollectorTests
{
    [Fact]
    public void OnPacketTrace_WhenInvoked_IncrementsCounterAndRecordsLatency()
    {
        var clock = TestClock.Create();
        using var meterListener = new MeterListener();
        long packetCount = 0;
        double recordedLatency = -1;

        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "Kable.Observability")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };

        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
        {
            if (instrument.Name == "kable.packets.count")
            {
                packetCount += measurement;
            }
        });

        meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, state) =>
        {
            if (instrument.Name == "kable.packets.latency_ms")
            {
                recordedLatency = measurement;
            }
        });

        meterListener.Start();

        using var collector = new KableMetricsCollector();

        collector.OnPacketTrace(new PacketTraceRecord(
            clock.GetUtcNow().UtcDateTime,
            PacketDirection.Tx,
            TrafficKind.AperiodicCommand,
            "TEST_TAG",
            ReadOnlyMemory<byte>.Empty,
            "REQ_PAYLOAD",
            TimeSpan.FromMilliseconds(42.5),
            LogLevel.Debug));

        meterListener.RecordObservableInstruments();

        packetCount.ShouldBe(1);
        recordedLatency.ShouldBe(42.5);
    }

    [Fact]
    public async Task Dispose_WhenCalledTwice_CompletesAllTraceChannels()
    {
        var collector = new KableMetricsCollector();
        collector.Dispose();
        collector.Dispose(); // idempotent

        (await collector.PeriodicStream.WaitToReadAsync()).ShouldBeFalse();
        (await collector.CommandStream.WaitToReadAsync()).ShouldBeFalse();
        (await collector.AlarmStream.WaitToReadAsync()).ShouldBeFalse();
    }
}
