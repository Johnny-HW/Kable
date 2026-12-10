namespace Kable.Gem300.Tests.Tracking;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Gem300.Tracking;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class E157MptTrackerTests
{
    private static void BindE157Roles(GemEngine engine)
    {
        var ceids = new Dictionary<string, uint>
        {
            [GemSemanticRoles.E157.ModuleProcessStarted] = 8001,
            [GemSemanticRoles.E157.ModuleProcessCompleted] = 8002,
            [GemSemanticRoles.E157.RecipeStepStarted] = 8003,
            [GemSemanticRoles.E157.RecipeStepCompleted] = 8004
        };

        foreach (KeyValuePair<string, uint> kvp in ceids)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            engine.Events.RegisterEvent(new GemEventDefinition(kvp.Value, kvp.Key, EnabledByDefault: true));
        }

        var vids = new Dictionary<string, uint>
        {
            [GemSemanticRoles.E157.ChamberId] = 8101,
            [GemSemanticRoles.E157.StepId] = 8102,
            [GemSemanticRoles.E157.StepName] = 8103,
            [GemSemanticRoles.E157.RecipeStepNumber] = 8104,
            [GemSemanticRoles.E40.RecipeId] = 8105
        };

        foreach (KeyValuePair<string, uint> kvp in vids)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            SecsItem initial = kvp.Key == GemSemanticRoles.E157.RecipeStepNumber ? SecsItem.U4(0) : SecsItem.A(string.Empty);
            engine.Variables.RegisterSvid(kvp.Value, kvp.Key, initial);
        }
    }

    [Theory]
    [InlineData(E157ModuleProcessState.Idle, E157ModuleProcessState.Executing, false)]
    [InlineData(E157ModuleProcessState.Idle, E157ModuleProcessState.Pause, false)]
    [InlineData(E157ModuleProcessState.Idle, E157ModuleProcessState.Setup, true)]
    [InlineData(E157ModuleProcessState.Setup, E157ModuleProcessState.Ready, true)]
    [InlineData(E157ModuleProcessState.Ready, E157ModuleProcessState.Executing, true)]
    [InlineData(E157ModuleProcessState.Executing, E157ModuleProcessState.Pause, true)]
    [InlineData(E157ModuleProcessState.Pause, E157ModuleProcessState.Executing, true)]
    [InlineData(E157ModuleProcessState.Pause, E157ModuleProcessState.Idle, false)]
    [InlineData(E157ModuleProcessState.Aborted, E157ModuleProcessState.Idle, true)]
    public async Task TryTransitionAsync_EnforcesValidModuleProcessStateMatrix(
        E157ModuleProcessState fromState,
        E157ModuleProcessState toState,
        bool expectedResult)
    {
        var tracker = new E157MptTracker(chamberId: "PM1");

        switch (fromState)
        {
            case E157ModuleProcessState.Setup:
                (await tracker.BeginSetupAsync("RCP_A")).Should().BeTrue();
                break;
            case E157ModuleProcessState.Ready:
                (await tracker.BeginSetupAsync("RCP_A")).Should().BeTrue();
                (await tracker.MarkReadyAsync()).Should().BeTrue();
                break;
            case E157ModuleProcessState.Executing:
                (await tracker.BeginSetupAsync("RCP_A")).Should().BeTrue();
                (await tracker.MarkReadyAsync()).Should().BeTrue();
                (await tracker.StartProcessAsync()).Should().BeTrue();
                break;
            case E157ModuleProcessState.Pause:
                (await tracker.BeginSetupAsync("RCP_A")).Should().BeTrue();
                (await tracker.MarkReadyAsync()).Should().BeTrue();
                (await tracker.StartProcessAsync()).Should().BeTrue();
                (await tracker.PauseAsync()).Should().BeTrue();
                break;
            case E157ModuleProcessState.Aborted:
                (await tracker.BeginSetupAsync("RCP_A")).Should().BeTrue();
                (await tracker.AbortAsync()).Should().BeTrue();
                break;
        }

        (await tracker.TryTransitionAsync(toState)).Should().Be(expectedResult);
        tracker.State.Should().Be(expectedResult ? toState : fromState);
    }

    [Theory]
    [InlineData(E157ModuleProcessState.Idle, false)]
    [InlineData(E157ModuleProcessState.Setup, false)]
    [InlineData(E157ModuleProcessState.Ready, false)]
    [InlineData(E157ModuleProcessState.Executing, true)]
    [InlineData(E157ModuleProcessState.Pause, false)]
    public async Task StartStepAsync_RequiresExecutingState(
        E157ModuleProcessState currentState,
        bool expectedResult)
    {
        var tracker = new E157MptTracker(chamberId: "PM2");
        if (currentState >= E157ModuleProcessState.Setup)
        {
            await tracker.BeginSetupAsync("RCP_B");
        }

        if (currentState >= E157ModuleProcessState.Ready)
        {
            await tracker.MarkReadyAsync();
        }

        if (currentState >= E157ModuleProcessState.Executing)
        {
            await tracker.StartProcessAsync();
        }

        if (currentState == E157ModuleProcessState.Pause)
        {
            await tracker.PauseAsync();
        }

        (await tracker.StartStepAsync(1, "S1", "Stabilize")).Should().Be(expectedResult);
        tracker.IsStepActive.Should().Be(expectedResult);
    }

    [Fact]
    public async Task FullModuleProcessAndSteps_EmitSemanticEventsAndAutoCompleteStepOnFinish()
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        engine.State.EnableComm();
        engine.State.EstablishComm();
        engine.State.GoRemote();
        BindE157Roles(engine);

        var tracker = new E157MptTracker(engine, "Chamber-A");
        var observedStates = new List<E157ModuleProcessState>();
        tracker.StateChanged += (_, args) => observedStates.Add(args.Snapshot.State);

        (await tracker.BeginSetupAsync("CVD_MAIN")).Should().BeTrue();
        (await tracker.MarkReadyAsync()).Should().BeTrue();
        (await tracker.StartProcessAsync()).Should().BeTrue();

        (await tracker.StartStepAsync(1, "STEP_PURGE", "N2 Purge")).Should().BeTrue();
        engine.Variables.TryGetValue(new GemId(8102), out SecsItem? stepIdVar).Should().BeTrue();
        stepIdVar!.GetString().Should().Be("STEP_PURGE");
        (await tracker.CompleteStepAsync()).Should().BeTrue();

        // Pause -> Resume -> Step 2 left active -> CompleteProcessAsync auto-completes Step 2
        (await tracker.PauseAsync()).Should().BeTrue();
        (await tracker.ResumeAsync()).Should().BeTrue();
        (await tracker.StartStepAsync(2, "STEP_DEP", "Deposition")).Should().BeTrue();
        (await tracker.CompleteProcessAsync()).Should().BeTrue();

        tracker.State.Should().Be(E157ModuleProcessState.Idle);
        tracker.IsStepActive.Should().BeFalse();
        observedStates.Should().Equal(
            E157ModuleProcessState.Setup,
            E157ModuleProcessState.Ready,
            E157ModuleProcessState.Executing,
            E157ModuleProcessState.Pause,
            E157ModuleProcessState.Executing,
            E157ModuleProcessState.Idle);

        // Events: ModuleProcessStarted, Step1Started, Step1Completed, Step2Started, Step2Completed, ModuleProcessCompleted
        transport.SentPrimaries.Should().HaveCount(6);
        transport.SentPrimaries.Should().OnlyContain(p => p.Stream == 6 && p.Function == 11);

        // Verify Abort clears active step and ResetToIdle restores Idle
        (await tracker.BeginSetupAsync("CVD_RETRY")).Should().BeTrue();
        (await tracker.MarkReadyAsync()).Should().BeTrue();
        (await tracker.StartProcessAsync()).Should().BeTrue();
        (await tracker.StartStepAsync(1, "STEP_RAMP", "Temp Ramp")).Should().BeTrue();
        (await tracker.AbortAsync()).Should().BeTrue();
        tracker.State.Should().Be(E157ModuleProcessState.Aborted);
        tracker.IsStepActive.Should().BeFalse();
        (await tracker.ResetToIdleAsync()).Should().BeTrue();
        tracker.State.Should().Be(E157ModuleProcessState.Idle);
    }
}
