using System;
using Kable.Alarms;
using Kable.Observability;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

namespace Kable.Tests.Cases.Observability;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class SessionHealthMonitorTests
{
    [Fact]
    public void SessionHealthMonitor_CalculatesMetricsAndJitterAccurately()
    {
        var alarmMgr = new AlarmManager();
        var monitor = new SessionHealthMonitor(windowSize: 10, jitterWarningThresholdMs: 25.0, alarmMgr, "DEV1");

        // Stable RTT sequence: 10, 10, 10, 10, 10
        for (int i = 0; i < 5; i++) monitor.RecordRtt(10.0);

        var snap1 = monitor.GetSnapshot();
        snap1.AverageRttMs.ShouldBe(10.0);
        snap1.JitterMs.ShouldBe(0.0);
        snap1.HealthScore.ShouldBe(100);

        // Inject jitter: 10, 50, 10, 50
        monitor.RecordRtt(50.0);
        monitor.RecordRtt(10.0);
        monitor.RecordRtt(60.0);

        var snap2 = monitor.GetSnapshot();
        snap2.JitterMs.ShouldBeGreaterThan(15.0);

        // Trigger timeout
        monitor.RecordTimeout();
        var snap3 = monitor.GetSnapshot();
        snap3.TimeoutCount.ShouldBe(1);
        snap3.PacketLossRate.ShouldBeGreaterThan(0);
    }
}
