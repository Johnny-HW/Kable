namespace Kable.Gem300.Tests.E94;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Gem300.E39;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E94;
using Kable.Gem300.Tests.TestHelpers;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E94ControlJobManagerTests
{
    private static async Task<SecsItem> SendAsync(
        GemEngine engine,
        FakeGemTransport transport,
        byte stream,
        byte function,
        SecsItem body)
    {
        await engine.Router.DispatchAsync(
            transport,
            HsmsMessage.CreateData(1, stream, function, replyExpected: true, systemBytes: 200, body));
        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        return reply.Body!;
    }

    private static SecsItem BuildCreateControlJobS14F9(
        string cjId,
        string carrierId,
        string pjId,
        bool autoStart)
    {
        return SecsItem.L(
            SecsItem.A($"ControlJob:{cjId}"),
            SecsItem.A("ControlJob"),
            SecsItem.L(
                SecsItem.L(SecsItem.A("ObjID"), SecsItem.A(cjId)),
                SecsItem.L(SecsItem.A("CarrierInputSpec"), SecsItem.L(SecsItem.A(carrierId))),
                SecsItem.L(SecsItem.A("ProcessingCtrlSpec"), SecsItem.L(SecsItem.L(SecsItem.A(pjId), SecsItem.L(), SecsItem.L()))),
                SecsItem.L(SecsItem.A("StartMethod"), SecsItem.Bool(autoStart)),
                SecsItem.L(SecsItem.A("DataCollectionPlan"), SecsItem.A("DCP01"))));
    }

    private static void BindGem300Roles(GemEngine engine)
    {
        engine.State.EnableComm();
        engine.State.EstablishComm();
        engine.State.GoRemote();

        var roles = new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E94.ControlJobCreated] = 7001,
            [GemSemanticRoles.E94.ControlJobSelected] = 7002,
            [GemSemanticRoles.E94.ControlJobStarted] = 7003,
            [GemSemanticRoles.E94.ControlJobPaused] = 7004,
            [GemSemanticRoles.E94.ControlJobResumed] = 7005,
            [GemSemanticRoles.E94.ControlJobCompleted] = 7006,
            [GemSemanticRoles.E94.ControlJobAborted] = 7007,
            [GemSemanticRoles.E94.ControlJobStopped] = 7008
        };

        foreach (KeyValuePair<string, uint> kvp in roles)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            engine.Events.RegisterEvent(new GemEventDefinition(kvp.Value, kvp.Key, EnabledByDefault: true));
        }
    }

    [Theory]
    [InlineData(true, E94ControlJobState.Executing, E40ProcessJobState.Processing)]
    [InlineData(false, E94ControlJobState.WaitingForStart, E40ProcessJobState.Queued)]
    public async Task S14F9_CreateObject_SupportsAutoStartAndHostStart(
        bool autoStart,
        E94ControlJobState expectedCjState,
        E40ProcessJobState expectedPjState)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        BindGem300Roles(engine);

        var oss = new E39ObjectServiceManager();
        var pjManager = new E40ProcessJobManager(oss, engine);
        var cjManager = new E94ControlJobManager(oss, pjManager, carriers: null, engine);
        oss.RegisterHandlers(engine.Router);
        pjManager.RegisterHandlers(engine.Router);

        await pjManager.CreateJobAsync(new E40ProcessJobCreateRequest(
            1,
            "PJ01",
            E40MaterialFormat.Carriers,
            [new E40MaterialSpec("CARR01", [1, 2])],
            new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "RCP01", new Dictionary<string, SecsItem>(StringComparer.Ordinal)),
            ProcessStart: false,
            PauseEvents: []));

        SecsItem s14f10 = await SendAsync(engine, transport, 14, 9, BuildCreateControlJobS14F9("CJ01", "CARR01", "PJ01", autoStart));
        s14f10[0].GetString().ShouldBe("ControlJob:CJ01");
        s14f10[2][0].GetU1().ShouldBe((byte)0);

        cjManager.TryGetControlJob("CJ01", out E94ControlJob? cj).ShouldBeTrue();
        cj!.State.ShouldBe(expectedCjState);
        pjManager.TryGetJob("PJ01", out E40ProcessJob? pj).ShouldBeTrue();
        pj!.State.ShouldBe(expectedPjState);
        transport.SentPrimaries.ShouldContain(p => p.Stream == 6 && p.Function == 11);
    }

    [Theory]
    [InlineData("Start", true, E94ControlJobState.Executing)]
    [InlineData("Deselect", true, E94ControlJobState.Queued)]
    [InlineData("Cancel", true, E94ControlJobState.Completed)]
    [InlineData("Stop", true, E94ControlJobState.Completed)]
    [InlineData("Abort", true, E94ControlJobState.Completed)]
    [InlineData("Pause", false, E94ControlJobState.WaitingForStart)]
    [InlineData("UnknownAction", false, E94ControlJobState.WaitingForStart)]
    public async Task S14F13_AttachedActions_FromWaitingForStart_EnforceRules(
        string command,
        bool expectSuccess,
        E94ControlJobState expectedState)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var pjManager = new E40ProcessJobManager(oss, engine);
        var cjManager = new E94ControlJobManager(oss, pjManager, carriers: null, engine);
        oss.RegisterHandlers(engine.Router);
        pjManager.RegisterHandlers(engine.Router);

        await pjManager.CreateJobAsync(new E40ProcessJobCreateRequest(
            1,
            "PJ01",
            E40MaterialFormat.Carriers,
            [new E40MaterialSpec("CARR01", [1])],
            new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "RCP01", new Dictionary<string, SecsItem>(StringComparer.Ordinal)),
            ProcessStart: false,
            PauseEvents: []));

        await SendAsync(engine, transport, 14, 9, BuildCreateControlJobS14F9("CJ01", "CARR01", "PJ01", autoStart: false));

        SecsItem s14f14 = await SendAsync(
            engine,
            transport,
            14,
            13,
            SecsItem.L(SecsItem.A("ControlJob:CJ01"), SecsItem.A(command), SecsItem.L()));

        (s14f14[1][0].GetU1() == 0).ShouldBe(expectSuccess);
        cjManager.TryGetControlJob("CJ01", out E94ControlJob? cj).ShouldBeTrue();
        cj!.State.ShouldBe(expectedState);
    }

    [Fact]
    public async Task EndToEnd_E87_E40_E94_Orchestration_PauseResume_Hoq_And_DeleteObject()
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        BindGem300Roles(engine);

        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine, new E87Options
        {
            BypassCarrierIdVerification = true,
            BypassSlotMapVerification = true,
            DefaultSlotCapacity = 2
        });
        var pjManager = new E40ProcessJobManager(oss, engine, carrierManager: cms);
        var cjManager = new E94ControlJobManager(oss, pjManager, cms, engine);
        oss.RegisterHandlers(engine.Router);
        cms.RegisterHandlers(engine.Router);
        pjManager.RegisterHandlers(engine.Router);

        cms.RegisterLoadPort(1);
        E87CarrierStateMachine carrier = await cms.CarrierArrivedAsync(1, "CARR01", [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);

        await pjManager.CreateJobAsync(new E40ProcessJobCreateRequest(
            1, "PJ01", E40MaterialFormat.Carriers, [new E40MaterialSpec("CARR01", [1])],
            new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "RCP01", new Dictionary<string, SecsItem>(StringComparer.Ordinal)), false, []));
        await pjManager.CreateJobAsync(new E40ProcessJobCreateRequest(
            2, "PJ02", E40MaterialFormat.Carriers, [new E40MaterialSpec("CARR01", [1])],
            new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "RCP02", new Dictionary<string, SecsItem>(StringComparer.Ordinal)), false, []));
        await pjManager.CreateJobAsync(new E40ProcessJobCreateRequest(
            3, "PJ03", E40MaterialFormat.Carriers, [new E40MaterialSpec("CARR01", [1])],
            new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "RCP03", new Dictionary<string, SecsItem>(StringComparer.Ordinal)), false, []));

        // CJ01 starts immediately (AutoStart); CJ02 (HostStart) & CJ03 (AutoStart) stay Queued
        await SendAsync(engine, transport, 14, 9, BuildCreateControlJobS14F9("CJ01", "CARR01", "PJ01", autoStart: true));
        await SendAsync(engine, transport, 14, 9, BuildCreateControlJobS14F9("CJ02", "CARR01", "PJ02", autoStart: false));
        await SendAsync(engine, transport, 14, 9, BuildCreateControlJobS14F9("CJ03", "CARR01", "PJ03", autoStart: true));

        carrier.AccessingStatus.ShouldBe(E87AccessingStatus.InAccess);

        // S14F11 DeleteObject must reject executing ControlJob
        SecsItem deleteFail = await SendAsync(engine, transport, 14, 11, SecsItem.L(SecsItem.A("ControlJob:CJ01"), SecsItem.L()));
        deleteFail[1][0].GetU1().ShouldBe((byte)1);

        // S14F13 HOQ moves CJ03 ahead of CJ02 in queue
        SecsItem hoqAck = await SendAsync(engine, transport, 14, 13, SecsItem.L(SecsItem.A("ControlJob:CJ03"), SecsItem.A("HOQ"), SecsItem.L()));
        hoqAck[1][0].GetU1().ShouldBe((byte)0);
        cjManager.GetQueuedControlJobIds().ShouldBe(["CJ03", "CJ02"]);

        // Pause & Resume CJ01 via S14F13 & S16F27
        (await SendAsync(engine, transport, 14, 13, SecsItem.L(SecsItem.A("ControlJob:CJ01"), SecsItem.A("Pause"), SecsItem.L())))[1][0].GetU1().ShouldBe((byte)0);
        pjManager.TryGetJob("PJ01", out E40ProcessJob? pj1).ShouldBeTrue();
        pj1!.State.ShouldBe(E40ProcessJobState.Paused);

        (await SendAsync(engine, transport, 16, 27, SecsItem.L(SecsItem.A("CJ01"), SecsItem.U1(3), SecsItem.L())))[1][0].GetBoolean().ShouldBeTrue();
        pj1.State.ShouldBe(E40ProcessJobState.Processing);

        // Completing PJ01 automatically completes CJ01, marks carrier complete, and auto-starts CJ03 (from HOQ)
        (await pjManager.CompleteProcessAsync("PJ01")).ShouldBeTrue();
        cjManager.TryGetControlJob("CJ01", out E94ControlJob? cj1).ShouldBeTrue();
        cj1!.State.ShouldBe(E94ControlJobState.Completed);
        cj1.Outcome.ShouldBe(E94CompletionOutcome.Completed);
        carrier.AccessingStatus.ShouldBe(E87AccessingStatus.CarrierComplete);

        cjManager.TryGetControlJob("CJ03", out E94ControlJob? cj3).ShouldBeTrue();
        cj3!.State.ShouldBe(E94ControlJobState.Executing);

        // S14F11 DeleteObject succeeds on Completed CJ01
        SecsItem deleteOk = await SendAsync(engine, transport, 14, 11, SecsItem.L(SecsItem.A("ControlJob:CJ01"), SecsItem.L()));
        deleteOk[1][0].GetU1().ShouldBe((byte)0);
        cjManager.TryGetControlJob("CJ01", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("Stop", E94CompletionOutcome.Stopped, E87AccessingStatus.CarrierStopped)]
    [InlineData("Abort", E94CompletionOutcome.Aborted, E87AccessingStatus.CarrierStopped)]
    public async Task S14F13_PauseThenTerminate_StopsLinkedProcessJobAndCarrier(
        string terminateAction,
        E94CompletionOutcome expectedOutcome,
        E87AccessingStatus expectedCarrierStatus)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine, new E87Options
        {
            BypassCarrierIdVerification = true,
            BypassSlotMapVerification = true,
            DefaultSlotCapacity = 2
        });
        var pjManager = new E40ProcessJobManager(oss, engine, carrierManager: cms);
        var cjManager = new E94ControlJobManager(oss, pjManager, cms, engine);
        oss.RegisterHandlers(engine.Router);
        pjManager.RegisterHandlers(engine.Router);

        cms.RegisterLoadPort(1);
        E87CarrierStateMachine carrier = await cms.CarrierArrivedAsync(1, "CARR01", [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);
        await pjManager.CreateJobAsync(new E40ProcessJobCreateRequest(
            1, "PJ-TERM", E40MaterialFormat.Carriers, [new E40MaterialSpec("CARR01", [1])],
            new E40RecipeSpec(E40RecipeMethod.RecipeOnly, "RCP01", new Dictionary<string, SecsItem>(StringComparer.Ordinal)), false, []));

        await SendAsync(engine, transport, 14, 9, BuildCreateControlJobS14F9("CJ-TERM", "CARR01", "PJ-TERM", autoStart: true));
        // Duplicate S14F9 fails
        SecsItem dupAck = await SendAsync(engine, transport, 14, 9, BuildCreateControlJobS14F9("CJ-TERM", "CARR01", "PJ-TERM", autoStart: true));
        dupAck[2][0].GetU1().ShouldBe((byte)1);

        SecsItem pauseReply = await SendAsync(
            engine,
            transport,
            14,
            13,
            SecsItem.L(SecsItem.A("ControlJob:CJ-TERM"), SecsItem.A("Pause"), SecsItem.L()));
        pauseReply[1][0].GetU1().ShouldBe((byte)0);

        SecsItem termReply = await SendAsync(
            engine,
            transport,
            14,
            13,
            SecsItem.L(SecsItem.A("ControlJob:CJ-TERM"), SecsItem.A(terminateAction), SecsItem.L()));
        termReply[1][0].GetU1().ShouldBe((byte)0);

        cjManager.TryGetControlJob("CJ-TERM", out E94ControlJob? cj).ShouldBeTrue();
        cj!.State.ShouldBe(E94ControlJobState.Completed);
        cj.Outcome.ShouldBe(expectedOutcome);
        pjManager.TryGetJob("PJ-TERM", out E40ProcessJob? pj).ShouldBeTrue();
        pj!.State.ShouldBe(E40ProcessJobState.Complete);
        carrier.AccessingStatus.ShouldBe(expectedCarrierStatus);
    }
}
