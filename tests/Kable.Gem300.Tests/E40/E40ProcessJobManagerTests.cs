namespace Kable.Gem300.Tests.E40;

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
using Kable.Gem300.Tests.TestHelpers;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E40ProcessJobManagerTests
{
    private static SecsItem BuildPrJobCreateEnh(
        string jobId,
        byte materialFormat = (byte)E40MaterialFormat.Carriers,
        string materialId = "CARR01",
        string recipeId = "RCP_ETCH_01",
        bool processStart = false)
    {
        SecsItem mtlItem = materialFormat == (byte)E40MaterialFormat.Carriers
            ? SecsItem.L(SecsItem.L(SecsItem.A(materialId), SecsItem.L(SecsItem.U1(1), SecsItem.U1(2))))
            : SecsItem.L(SecsItem.A(materialId));

        return SecsItem.L(
            SecsItem.U4(1),
            SecsItem.A(jobId),
            SecsItem.B(materialFormat),
            mtlItem,
            SecsItem.L(SecsItem.U1(1), SecsItem.A(recipeId), SecsItem.L()),
            SecsItem.Bool(processStart),
            SecsItem.L());
    }

    private static async Task<SecsItem> SendS16Async(
        GemEngine engine,
        FakeGemTransport transport,
        byte function,
        SecsItem? body = null)
    {
        await engine.Router.DispatchAsync(
            transport,
            HsmsMessage.CreateData(1, 16, function, replyExpected: true, systemBytes: 100, body));
        transport.Replies.TryDequeue(out var reply).ShouldBeTrue();
        return reply.Body!;
    }

    private static void BindE40Roles(GemEngine engine)
    {
        engine.State.EnableComm();
        engine.State.EstablishComm();
        engine.State.GoRemote();

        var roles = new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E40.ProcessJobCreated] = 6001,
            [GemSemanticRoles.E40.ProcessJobStarted] = 6002,
            [GemSemanticRoles.E40.ProcessJobPaused] = 6003,
            [GemSemanticRoles.E40.ProcessJobResumed] = 6004,
            [GemSemanticRoles.E40.ProcessJobCompleted] = 6005,
            [GemSemanticRoles.E40.ProcessJobAborted] = 6006,
            [GemSemanticRoles.E40.ProcessJobStopped] = 6007
        };

        foreach (KeyValuePair<string, uint> kvp in roles)
        {
            engine.Roles.Bind(kvp.Key, kvp.Value);
            engine.Events.RegisterEvent(new GemEventDefinition(kvp.Value, kvp.Key, EnabledByDefault: true));
        }
    }

    [Theory]
    [InlineData((byte)E40MaterialFormat.Carriers, false, true, E40ProcessJobState.Queued)]
    [InlineData((byte)E40MaterialFormat.Carriers, true, true, E40ProcessJobState.Processing)]
    [InlineData((byte)E40MaterialFormat.Substrates, false, true, E40ProcessJobState.Queued)]
    public async Task S16F11_PRJobCreateEnh_CreatesJobAndProjectsToE39(
        byte materialFormat,
        bool processStart,
        bool expectedAck,
        E40ProcessJobState expectedState)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        BindE40Roles(engine);

        var oss = new E39ObjectServiceManager();
        var pjManager = new E40ProcessJobManager(oss, engine);
        oss.RegisterHandlers(engine.Router);
        pjManager.RegisterHandlers(engine.Router);

        SecsItem s16f12 = await SendS16Async(
            engine,
            transport,
            11,
            BuildPrJobCreateEnh("PJ01", materialFormat, "MAT01", "RCP01", processStart));

        s16f12[0].GetString().ShouldBe("PJ01");
        s16f12[1][0].GetBoolean().ShouldBe(expectedAck);
        pjManager.TryGetJob("PJ01", out E40ProcessJob? job).ShouldBeTrue();
        job!.State.ShouldBe(expectedState);

        // Verify E39 live attribute projection
        SecsItem s14f1 = SecsItem.L(
            SecsItem.A("ProcessJob:PJ01"),
            SecsItem.A("ProcessJob"),
            SecsItem.L(),
            SecsItem.L(),
            SecsItem.L(SecsItem.A("PRState"), SecsItem.A("RecID")));
        await engine.Router.DispatchAsync(transport, HsmsMessage.CreateData(1, 14, 1, true, 101, s14f1));
        transport.Replies.TryDequeue(out var s14f2).ShouldBeTrue();
        s14f2.Body![0][0][1][0][1].GetU1().ShouldBe((byte)expectedState);
        s14f2.Body![0][0][1][1][1].GetString().ShouldBe("RCP01");
        transport.SentPrimaries.ShouldContain(p => p.Stream == 6 && p.Function == 11);
    }

    [Theory]
    [InlineData(3, 2, true, 1u)]
    [InlineData(2, 3, false, 2u)]
    [InlineData(2, 2, true, 0u)]
    public async Task S16F15_MultiCreate_S16F21_GetSpace_And_S16F17_Dequeue_RespectCapacity(
        int maxCapacity,
        int batchSize,
        bool expectBatchSuccess,
        uint expectedRemainingSpace)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var pjManager = new E40ProcessJobManager(oss, engine, new E40Options { MaxQueueCapacity = maxCapacity });
        pjManager.RegisterHandlers(engine.Router);

        var jobDefs = new SecsItem[batchSize];
        for (int i = 0; i < batchSize; i++)
        {
            jobDefs[i] = SecsItem.L(
                SecsItem.A($"PJ{i + 1:D2}"),
                SecsItem.B((byte)E40MaterialFormat.Carriers),
                SecsItem.L(SecsItem.L(SecsItem.A("CARR01"), SecsItem.L(SecsItem.U1(1)))),
                SecsItem.L(SecsItem.U1(1), SecsItem.A("RCP01"), SecsItem.L()),
                SecsItem.Bool(false),
                SecsItem.L());
        }

        SecsItem s16f16 = await SendS16Async(engine, transport, 15, SecsItem.L(SecsItem.U4(10), SecsItem.L(jobDefs)));
        s16f16[1][0].GetBoolean().ShouldBe(expectBatchSuccess);
        s16f16[0].Count.ShouldBe(expectBatchSuccess ? batchSize : 0);

        SecsItem spaceBefore = await SendS16Async(engine, transport, 21, SecsItem.L());
        spaceBefore.GetU4().ShouldBe(expectedRemainingSpace);

        if (expectBatchSuccess)
        {
            SecsItem allJobs = await SendS16Async(engine, transport, 19, SecsItem.L());
            allJobs.Count.ShouldBe(batchSize);

            SecsItem dequeueAck = await SendS16Async(engine, transport, 17, SecsItem.L(SecsItem.A("PJ01")));
            dequeueAck[1][0].GetBoolean().ShouldBeTrue();
            (await SendS16Async(engine, transport, 21, SecsItem.L())).GetU4().ShouldBe(expectedRemainingSpace + 1);
        }
    }

    [Theory]
    [InlineData("START", "PAUSE", true, E40ProcessJobState.Paused)]
    [InlineData("START", "RESUME", false, E40ProcessJobState.Processing)]
    [InlineData("START", "STOP", true, E40ProcessJobState.Complete)]
    [InlineData("START", "ABORT", true, E40ProcessJobState.Complete)]
    [InlineData(null, "CANCEL", true, E40ProcessJobState.Complete)]
    public async Task S16F5_PRCommand_And_S16F27_Control_DriveLifecycleStates(
        string? firstCommand,
        string secondCommand,
        bool expectSecondSuccess,
        E40ProcessJobState expectedFinalState)
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        BindE40Roles(engine);

        var oss = new E39ObjectServiceManager();
        var pjManager = new E40ProcessJobManager(oss, engine);
        pjManager.RegisterHandlers(engine.Router);

        await SendS16Async(engine, transport, 11, BuildPrJobCreateEnh("PJ-CMD"));

        if (firstCommand is not null)
        {
            SecsItem firstAck = await SendS16Async(
                engine,
                transport,
                5,
                SecsItem.L(SecsItem.U4(1), SecsItem.A("PJ-CMD"), SecsItem.A(firstCommand), SecsItem.L()));
            firstAck[1][0].GetBoolean().ShouldBeTrue();
        }

        SecsItem secondAck = await SendS16Async(
            engine,
            transport,
            27,
            SecsItem.L(SecsItem.A("PJ-CMD"), SecsItem.A(secondCommand), SecsItem.L()));
        secondAck[1][0].GetBoolean().ShouldBe(expectSecondSuccess);

        pjManager.TryGetJob("PJ-CMD", out E40ProcessJob? job).ShouldBeTrue();
        job!.State.ShouldBe(expectedFinalState);
    }

    [Fact]
    public async Task PRJobCreateEnh_RejectsUnverifiedCarrier_WhenAutoCreatedCarriersDisabled()
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var cms = new E87CarrierManager(oss, engine, new E87Options
        {
            BypassCarrierIdVerification = false,
            BypassSlotMapVerification = false,
            DefaultSlotCapacity = 2
        });
        cms.RegisterLoadPort(1);
        await cms.CarrierArrivedAsync(1, "CARR-UNVERIFIED", [E87SlotState.CorrectlyOccupied, E87SlotState.Empty]);

        var pjManager = new E40ProcessJobManager(oss, engine, new E40Options { AllowAutoCreatedCarriers = false }, cms);
        pjManager.RegisterHandlers(engine.Router);

        SecsItem s16f12 = await SendS16Async(
            engine,
            transport,
            11,
            BuildPrJobCreateEnh("PJ-REJECT", (byte)E40MaterialFormat.Carriers, "CARR-UNVERIFIED"));

        s16f12[1][0].GetBoolean().ShouldBeFalse();
        pjManager.TryGetJob("PJ-REJECT", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task DuplicateCreate_And_DequeueWhileProcessing_AreRejected()
    {
        await using var transport = new FakeGemTransport();
        await using var engine = new GemEngine(transport, GemFabProfiles.Fab300mm());
        var oss = new E39ObjectServiceManager();
        var pjManager = new E40ProcessJobManager(oss, engine);
        pjManager.RegisterHandlers(engine.Router);

        SecsItem create = BuildPrJobCreateEnh("PJ-DUP", (byte)E40MaterialFormat.Carriers, "CARR01", "RCP01", processStart: true);
        (await SendS16Async(engine, transport, 11, create))[1][0].GetBoolean().ShouldBeTrue();
        (await SendS16Async(engine, transport, 11, create))[1][0].GetBoolean().ShouldBeFalse();

        SecsItem dequeueRunning = await SendS16Async(engine, transport, 17, SecsItem.L(SecsItem.A("PJ-DUP")));
        dequeueRunning[1][0].GetBoolean().ShouldBeFalse();
    }
}
