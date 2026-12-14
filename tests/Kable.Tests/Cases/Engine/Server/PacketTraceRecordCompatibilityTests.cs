namespace Kable.Tests.Cases.Engine.Server;

using System;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Observability;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class PacketTraceRecordCompatibilityTests
{
    [Fact]
    public void LegacyConstructor_SetsConnectionIdToNull_PreservesAllFields()
    {
        // Arrange
        var now = TestClock.Create().GetUtcNow().UtcDateTime;
        var bytes = new byte[] { 0x01, 0x02, 0x03 };
        var latency = TimeSpan.FromMilliseconds(5);

        // Act - Call original constructor without connectionId
        var record = new PacketTraceRecord(
            timestampUtc: now,
            direction: PacketDirection.Rx,
            kind: TrafficKind.AperiodicCommand,
            tag: "TEST_TAG",
            rawBytes: bytes,
            parsedText: "REQ_A",
            latency: latency,
            level: LogLevel.Warning,
            deviceId: "DEV-01",
            sequenceNo: 12345L);

        // Assert
        record.ConnectionId.ShouldBeNull();
        record.TimestampUtc.ShouldBe(now);
        record.Direction.ShouldBe(PacketDirection.Rx);
        record.Kind.ShouldBe(TrafficKind.AperiodicCommand);
        record.Tag.ShouldBe("TEST_TAG");
        record.RawBytes.ToArray().ShouldBe(bytes);
        record.ParsedText.ShouldBe("REQ_A");
        record.Latency.ShouldBe(latency);
        record.Level.ShouldBe(LogLevel.Warning);
        record.DeviceId.ShouldBe("DEV-01");
        record.SequenceNo.ShouldBe(12345L);
    }

    [Fact]
    public void NewConstructor_WithConnectionId_PreservesConnectionIdAndAllFields()
    {
        // Arrange
        var now = TestClock.Create().GetUtcNow().UtcDateTime;
        var bytes = new byte[] { 0xAA, 0xBB };
        var latency = TimeSpan.FromMilliseconds(12);

        // Act - Call new constructor with explicit connectionId
        var record = new PacketTraceRecord(
            connectionId: "conn-tcp-998",
            timestampUtc: now,
            direction: PacketDirection.Tx,
            kind: TrafficKind.PeriodicTelemetry,
            tag: "STATUS_TX",
            rawBytes: bytes,
            parsedText: "STAT_OK",
            latency: latency,
            level: LogLevel.Information,
            deviceId: "ROBOT-A",
            sequenceNo: 54321L);

        // Assert
        record.ConnectionId.ShouldBe("conn-tcp-998");
        record.TimestampUtc.ShouldBe(now);
        record.Direction.ShouldBe(PacketDirection.Tx);
        record.Kind.ShouldBe(TrafficKind.PeriodicTelemetry);
        record.Tag.ShouldBe("STATUS_TX");
        record.RawBytes.ToArray().ShouldBe(bytes);
        record.ParsedText.ShouldBe("STAT_OK");
        record.Latency.ShouldBe(latency);
        record.Level.ShouldBe(LogLevel.Information);
        record.DeviceId.ShouldBe("ROBOT-A");
        record.SequenceNo.ShouldBe(54321L);
    }
}
