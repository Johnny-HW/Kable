namespace Kable.Gem.Tests.Models;

using System;
using System.Collections.Generic;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemModelsAndOptionsTests
{
    [Fact]
    public void GemOptions_DefaultsAndOverrides_ArePreserved()
    {
        var defaults = new GemOptions();
        defaults.ModelName.ShouldBe("Kable.Gem");
        defaults.EstablishCommDelay.ShouldBe(TimeSpan.FromSeconds(10));
        defaults.DefaultControlState.ShouldBe(GemControlState.OnlineRemote);
        defaults.SpoolFullPolicy.ShouldBe(GemSpoolFullPolicy.Overwrite);
        defaults.MaxSpoolCount.ShouldBe(10_000);
        defaults.MaxSpoolTransmit.ShouldBe(0);

        var clock = new FakeTimeProvider();
        var custom = new GemOptions
        {
            ModelName = "TOOL-X1",
            SoftwareRevision = "2.1.0",
            DeviceId = 7,
            EstablishCommDelay = TimeSpan.FromSeconds(30),
            DefaultControlState = GemControlState.OnlineLocal,
            MaxSpoolTransmit = 50,
            MaxSpoolCount = 500,
            SpoolFullPolicy = GemSpoolFullPolicy.DiscardNew,
            SpoolDatabasePath = "spool.db",
            TimeProvider = clock
        };

        custom.ModelName.ShouldBe("TOOL-X1");
        custom.SoftwareRevision.ShouldBe("2.1.0");
        custom.DeviceId.ShouldBe((ushort)7);
        custom.EstablishCommDelay.ShouldBe(TimeSpan.FromSeconds(30));
        custom.DefaultControlState.ShouldBe(GemControlState.OnlineLocal);
        custom.MaxSpoolTransmit.ShouldBe(50);
        custom.MaxSpoolCount.ShouldBe(500);
        custom.SpoolFullPolicy.ShouldBe(GemSpoolFullPolicy.DiscardNew);
        custom.SpoolDatabasePath.ShouldBe("spool.db");
        custom.TimeProvider.ShouldBeSameAs(clock);
    }

    [Fact]
    public void DomainModels_ConstructWithExpectedValues()
    {
        var svid = new GemVariableDefinition(
            Id: 100,
            Name: "ChamberPressure",
            Format: SecsItemFormat.F8,
            Units: "Torr",
            Kind: GemVariableKind.Svid,
            DefaultValue: SecsItem.F8(0.0));
        svid.Kind.ShouldBe(GemVariableKind.Svid);
        svid.Units.ShouldBe("Torr");

        var alarm = new GemAlarmDefinition(1, "OverTemp", Code: 0x05, SetEventId: 1001, ClearEventId: 1002);
        alarm.SetEventId.ShouldBe(new GemId(1001));

        var ceid = new GemEventDefinition(2001, "ProcessStarted", EnabledByDefault: true);
        var rpt = new GemReportDefinition(3001, [100, 101]);
        ceid.Name.ShouldBe("ProcessStarted");
        rpt.VariableIds.Count.ShouldBe(2);

        var cmd = new GemRemoteCommandRequest(
            "PP-SELECT",
            new Dictionary<string, SecsItem>(StringComparer.Ordinal) { ["PPID"] = SecsItem.A("RECIPE_A") });
        var result = new GemRemoteCommandResult(
            GemHcack.InvalidParameter,
            [new GemRemoteCommandParameterAck("PPID", 3)]);
        result.Hcack.ShouldBe(GemHcack.InvalidParameter);
        cmd.Command.ShouldBe("PP-SELECT");

        var limit = new GemLimitDefinition(100, 1, SecsItem.F8(10.0), SecsItem.F8(1.0));
        var transition = new GemLimitTransition(100, 1, GemLimitZone.InLimits, GemLimitZone.AboveUpper, SecsItem.F8(11.5));
        transition.CurrentZone.ShouldBe(GemLimitZone.AboveUpper);
        limit.Enabled.ShouldBeTrue();
    }

    [Fact]
    public void StoreContracts_RecordsConstructCleanly()
    {
        var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var spoolRecord = new GemSpoolRecord(1, 6, 11, new byte[] { 1, 2, 3 }, now);
        var stats = new GemSpoolStats(1, 5, 4, 0, now);
        var recipe = new GemRecipe(
            "RECIPE_01",
            new byte[] { 0xAA, 0xBB },
            IsFormatted: true,
            [new GemCcodeCommand("10", [SecsItem.A("HEAT")])]);

        spoolRecord.SequenceId.ShouldBe(1);
        stats.Count.ShouldBe(1);
        recipe.IsFormatted.ShouldBeTrue();
        recipe.CcodeCommands!.ShouldHaveSingleItem();
    }
}
