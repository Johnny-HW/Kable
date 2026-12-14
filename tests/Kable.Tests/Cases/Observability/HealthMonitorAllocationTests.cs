namespace Kable.Tests.Cases.Observability;

using Kable.Alarms;
using Kable.Observability;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class HealthMonitorAllocationTests
{
    [Fact]
    public void MonitoringWithoutAlarmDoesNotAllocateSnapshotForEverySample()
    {
        var monitor = new SessionHealthMonitor(50, 1000000, new AlarmManager());
        for (int i = 0; i < 100; i++) monitor.RecordRtt(i % 10);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) monitor.RecordRtt(i % 10);
        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
        (monitor.GetSnapshot().JitterMs > 0).ShouldBeTrue();
    }
}
