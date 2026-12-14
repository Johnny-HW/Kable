namespace Kable.Gem300.Tests.Tracking;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Common.Testing.Traits;
using System.Linq;
using Shouldly;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Gem300.Tracking;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E116EptTrackerTests
{
    private static void BindE116Roles(GemEngine engine)
    {
        var ceids = new Dictionary<string, uint>
        {
            [GemSemanticRoles.E116.EptStateChanged] = 7001,
            [GemSemanticRoles.E116.EptBlocked] = 7002,
            [GemSemanticRoles.E116.EptUnblocked] = 7003
        };

        foreach (KeyValuePair<string, uint> kvp in ceids)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            engine.Events.RegisterEvent(new GemEventDefinition(kvp.Value, kvp.Key, EnabledByDefault: true));
        }

        var vids = new Dictionary<string, uint>
        {
            [GemSemanticRoles.E116.EptState] = 7101,
            [GemSemanticRoles.E116.PreviousEptState] = 7102,
            [GemSemanticRoles.E116.BlockedReason] = 7103,
            [GemSemanticRoles.E116.TaskName] = 7104
        };

        foreach (KeyValuePair<string, uint> kvp in vids)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            SecsItem initial = kvp.Key is GemSemanticRoles.E116.EptState or GemSemanticRoles.E116.PreviousEptState
                ? SecsItem.U1(0)
                : SecsItem.A(string.Empty);
            engine.Variables.RegisterSvid(kvp.Value, kvp.Key, initial);
        }
    }

    [Theory]
    [InlineData(E116EptState.Idle, null, E116TaskType.None, null, 1)]
    [InlineData(E116EptState.Busy, "EtchStep", E116TaskType.Process, null, 1)]
    [InlineData(E116EptState.Blocked, "WaferTransfer", E116TaskType.Transfer, "LoadPort2Busy", 2)]
    public async Task Transitions_UpdateVariablesAndEmitExpectedSemanticEvents(
        E116EptState targetState,
        string? taskName,
        E116TaskType taskType,
        string? blockedReason,
        int expectedEventCount)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        engine.State.EnableComm();
        engine.State.EstablishComm();
        engine.State.GoRemote();
        BindE116Roles(engine);

        var tracker = new E116EptTracker(engine, "ChamberA");
        bool changed = await tracker.TransitionAsync(targetState, taskName, taskType, blockedReason);

        changed.ShouldBeTrue();
        tracker.State.ShouldBe(targetState);
        tracker.PreviousState.ShouldBe(E116EptState.NoState);
        tracker.TaskName.ShouldBe(taskName ?? string.Empty);
        tracker.TaskType.ShouldBe(taskType);
        tracker.BlockedReason.ShouldBe(blockedReason ?? string.Empty);

        engine.Variables.TryGetValue(new GemId(7101), out SecsItem? eptStateVar).ShouldBeTrue();
        eptStateVar!.GetU1().ShouldBe((byte)targetState);
        transport.SentPrimaries.Count().ShouldBe(expectedEventCount);
    }

    [Theory]
    [InlineData(false, true, 4)]  // NoState -> Blocked(2) -> Idle(2) = 4
    [InlineData(true, false, 5)]  // NoState -> Busy(1) -> Blocked(2) -> Busy(2) = 5
    public async Task BlockedToUnblockedTransitions_EmitUnblockedAndStateChanged(
        bool startBusy,
        bool unblockToIdle,
        int expectedTotalEvents)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        engine.State.EnableComm();
        engine.State.EstablishComm();
        engine.State.GoRemote();
        BindE116Roles(engine);

        var tracker = new E116EptTracker(engine, "Equipment");
        if (startBusy)
        {
            await tracker.SetBusyAsync("ProcessLot", E116TaskType.Process);
        }

        await tracker.SetBlockedAsync("WaitingForHost", "ProcessLot", E116TaskType.Process);

        bool unblocked = unblockToIdle
            ? await tracker.SetIdleAsync()
            : await tracker.SetBusyAsync("ProcessLot", E116TaskType.Process);

        unblocked.ShouldBeTrue();
        tracker.BlockedReason.ShouldBeEmpty();
        tracker.PreviousState.ShouldBe(E116EptState.Blocked);
        transport.SentPrimaries.Count().ShouldBe(expectedTotalEvents);
    }

    [Fact]
    public async Task DurationTracking_AndDuplicateTransitionGuard_WorkWithFakeTimeProvider()
    {
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var tracker = new E116EptTracker(eventPublisher: null, moduleId: "EFEM", timeProvider: timeProvider);

        await tracker.SetIdleAsync();
        (await tracker.SetIdleAsync()).ShouldBeFalse();

        timeProvider.Advance(TimeSpan.FromSeconds(42));
        tracker.GetTimeInCurrentState().ShouldBe(TimeSpan.FromSeconds(42));

        await tracker.SetBusyAsync("AlignWafer", E116TaskType.Inspection);
        tracker.GetTimeInCurrentState().ShouldBe(TimeSpan.Zero);

        Func<Task> invalidBlocked = () => tracker.SetBlockedAsync("   ");
        await Should.ThrowAsync<ArgumentException>(invalidBlocked);
    }
}
