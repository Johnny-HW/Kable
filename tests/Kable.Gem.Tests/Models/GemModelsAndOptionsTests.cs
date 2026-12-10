namespace Kable.Gem.Tests.Models;

using System;
using System.Collections.Generic;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class GemModelsAndOptionsTests
{
    [Fact]
    public void GemOptions_DefaultsAndOverrides_ArePreserved()
    {
        var defaults = new GemOptions();
        Assert.Equal("Kable.Gem", defaults.ModelName);
        Assert.Equal(TimeSpan.FromSeconds(10), defaults.EstablishCommDelay);
        Assert.Equal(GemControlState.OnlineRemote, defaults.DefaultControlState);
        Assert.Equal(GemSpoolFullPolicy.Overwrite, defaults.SpoolFullPolicy);
        Assert.Equal(10_000, defaults.MaxSpoolCount);
        Assert.Equal(0, defaults.MaxSpoolTransmit);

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

        Assert.Equal("TOOL-X1", custom.ModelName);
        Assert.Equal("2.1.0", custom.SoftwareRevision);
        Assert.Equal((ushort)7, custom.DeviceId);
        Assert.Equal(TimeSpan.FromSeconds(30), custom.EstablishCommDelay);
        Assert.Equal(GemControlState.OnlineLocal, custom.DefaultControlState);
        Assert.Equal(50, custom.MaxSpoolTransmit);
        Assert.Equal(500, custom.MaxSpoolCount);
        Assert.Equal(GemSpoolFullPolicy.DiscardNew, custom.SpoolFullPolicy);
        Assert.Equal("spool.db", custom.SpoolDatabasePath);
        Assert.Same(clock, custom.TimeProvider);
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
        Assert.Equal(GemVariableKind.Svid, svid.Kind);
        Assert.Equal("Torr", svid.Units);

        var alarm = new GemAlarmDefinition(1, "OverTemp", Code: 0x05, SetEventId: 1001, ClearEventId: 1002);
        Assert.Equal(new GemId(1001), alarm.SetEventId);

        var ceid = new GemEventDefinition(2001, "ProcessStarted", EnabledByDefault: true);
        var rpt = new GemReportDefinition(3001, [100, 101]);
        Assert.Equal("ProcessStarted", ceid.Name);
        Assert.Equal(2, rpt.VariableIds.Count);

        var cmd = new GemRemoteCommandRequest(
            "PP-SELECT",
            new Dictionary<string, SecsItem>(StringComparer.Ordinal) { ["PPID"] = SecsItem.A("RECIPE_A") });
        var result = new GemRemoteCommandResult(
            GemHcack.InvalidParameter,
            [new GemRemoteCommandParameterAck("PPID", 3)]);
        Assert.Equal(GemHcack.InvalidParameter, result.Hcack);
        Assert.Equal("PP-SELECT", cmd.Command);

        var limit = new GemLimitDefinition(100, 1, SecsItem.F8(10.0), SecsItem.F8(1.0));
        var transition = new GemLimitTransition(100, 1, GemLimitZone.InLimits, GemLimitZone.AboveUpper, SecsItem.F8(11.5));
        Assert.Equal(GemLimitZone.AboveUpper, transition.CurrentZone);
        Assert.True(limit.Enabled);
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

        Assert.Equal(1, spoolRecord.SequenceId);
        Assert.Equal(1, stats.Count);
        Assert.True(recipe.IsFormatted);
        Assert.Single(recipe.CcodeCommands!);
    }
}
