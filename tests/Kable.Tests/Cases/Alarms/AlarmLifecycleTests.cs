using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Kable.Alarms;
using Kable.Localization;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

namespace Kable.Tests.Cases.Alarms;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class AlarmLifecycleTests
{
    [Fact]
    public void RaiseAlarm_ShouldTrackInActiveAlarms()
    {
        var manager = new AlarmManager();

        manager.RaiseAlarm(
            alarmId: "ALM_001",
            deviceId: "ROBOT_1",
            severity: AlarmSeverity.Critical,
            description: "Robot motion timeout");

        manager.ActiveAlarms.ShouldHaveSingleItem();
        var active = manager.ActiveAlarms.First();
        active.AlarmId.ShouldBe("ALM_001");
        active.DeviceId.ShouldBe("ROBOT_1");
        active.State.ShouldBe(AlarmState.Set);
        active.Severity.ShouldBe(AlarmSeverity.Critical);
    }

    [Fact]
    public void ClearAlarm_ShouldRemoveFromActiveAlarms()
    {
        var manager = new AlarmManager();

        manager.RaiseAlarm("ALM_002", "LP_1", AlarmSeverity.Critical, "Disconnected");
        manager.ActiveAlarms.ShouldHaveSingleItem();

        var cleared = manager.ClearAlarm("ALM_002", "LP_1", "Operator reset");
        cleared.ShouldBeTrue();
        manager.ActiveAlarms.ShouldBeEmpty();
    }

    [Fact]
    public async Task AlarmStream_ShouldPublishStateChanges()
    {
        var manager = new AlarmManager();
        var received = new List<AlarmRecord>();

        manager.RaiseAlarm("ALM_003", "ALIGNER", AlarmSeverity.Warning, "Checksum err");
        manager.ClearAlarm("ALM_003", "ALIGNER", "Auto recover");

        while (manager.AlarmStream.TryRead(out var item))
        {
            received.Add(item);
        }

        received.Count.ShouldBe(2);
        received[0].State.ShouldBe(AlarmState.Set);
        received[0].AlarmId.ShouldBe("ALM_003");
        received[1].State.ShouldBe(AlarmState.Clear);
        received[1].Description.ShouldBe("Auto recover");
    }

    [Fact]
    public void ClearAll_ShouldClearEveryActiveAlarm()
    {
        var manager = new AlarmManager();

        manager.RaiseAlarm("ALM_A", "DEV1", AlarmSeverity.Warning, "Test A");
        manager.RaiseAlarm("ALM_B", "DEV2", AlarmSeverity.Critical, "Test B");

        manager.ActiveAlarms.Count.ShouldBe(2);

        manager.ClearAll();

        manager.ActiveAlarms.ShouldBeEmpty();
    }
}
