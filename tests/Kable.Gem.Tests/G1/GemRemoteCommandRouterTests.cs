namespace Kable.Gem.Tests.G1;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Commands;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemRemoteCommandRouterTests
{
    [Fact]
    public async Task S2F41_RoutesCommandParsesParametersAndBuildsS2F42Ack()
    {
        var router = new GemRemoteCommandRouter();
        GemRemoteCommandRequest? captured = null;

        router.RegisterHandler("PP-SELECT", (req, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            captured = req;
            if (!req.Parameters.TryGetValue("PPID", out SecsItem? ppid) || string.IsNullOrEmpty(ppid.GetString()))
            {
                return Task.FromResult(new GemRemoteCommandResult(
                    GemHcack.InvalidParameter,
                    [new GemRemoteCommandParameterAck("PPID", 2)]));
            }

            return Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge));
        });

        router.HasHandler("PP-SELECT").ShouldBeTrue();

        // Valid command
        SecsItem okAck = await router.HandleS2F41Async(SecsItem.L(
            SecsItem.A("PP-SELECT"),
            SecsItem.L(
                SecsItem.L(SecsItem.A("PPID"), SecsItem.A("RECIPE_A")),
                SecsItem.L(SecsItem.A("PORT"), SecsItem.U1(1)))));

        okAck[0].GetBytes()[0].ShouldBe((byte)GemHcack.Acknowledge);
        okAck[1].Count.ShouldBe(0);
        captured.ShouldNotBeNull();
        captured!.Command.ShouldBe("PP-SELECT");
        captured.Parameters["PPID"].GetString().ShouldBe("RECIPE_A");
        captured.Parameters["PORT"].GetU1().ShouldBe((byte)1);

        // Parameter validation failure -> HCACK 3 + CPACK list
        SecsItem errAck = await router.HandleS2F41Async(SecsItem.L(
            SecsItem.A("PP-SELECT"),
            SecsItem.L(SecsItem.L(SecsItem.A("PPID"), SecsItem.A(string.Empty)))));

        errAck[0].GetBytes()[0].ShouldBe((byte)GemHcack.InvalidParameter);
        errAck[1].Items.ShouldHaveSingleItem();
        errAck[1][0][0].GetString().ShouldBe("PPID");
        errAck[1][0][1].GetBytes()[0].ShouldBe((byte)2);

        // Unregistered command -> HCACK 1
        SecsItem unknownAck = await router.HandleS2F41Async(SecsItem.L(SecsItem.A("UNKNOWN"), SecsItem.L()));
        unknownAck[0].GetBytes()[0].ShouldBe((byte)GemHcack.InvalidCommand);

        router.UnregisterHandler("PP-SELECT").ShouldBeTrue();
        router.HasHandler("PP-SELECT").ShouldBeFalse();
    }

    [Fact]
    public async Task S2F49_SupportsFourAndFiveElementEnhancedCommands()
    {
        var router = new GemRemoteCommandRouter();
        var received = new List<GemRemoteCommandRequest>();

        router.RegisterHandler("CREATE_JOB", (req, _) =>
        {
            received.Add(req);
            return Task.FromResult(new GemRemoteCommandResult(GemHcack.AcknowledgeAsync));
        });

        // 4-element S2F49: <DATAID, OBJSPEC, RCMD, PARAMS>
        SecsItem ack4 = await router.HandleS2F49Async(SecsItem.L(
            SecsItem.U4(10),
            SecsItem.A("CARRIER_01"),
            SecsItem.A("CREATE_JOB"),
            SecsItem.L(SecsItem.L(SecsItem.A("SLOTS"), SecsItem.L(SecsItem.U1(1), SecsItem.U1(2))))));

        ack4[0].GetBytes()[0].ShouldBe((byte)GemHcack.AcknowledgeAsync);
        received[0].ObjectSpecifier.ShouldBe("CARRIER_01");
        received[0].ObjectType.ShouldBeNull();
        received[0].Parameters["SLOTS"].Count.ShouldBe(2);

        // 5-element S2F49: <DATAID, OBJSPEC, OBJTYPE, RCMD, PARAMS>
        SecsItem ack5 = await router.HandleS2F49Async(SecsItem.L(
            SecsItem.U4(11),
            SecsItem.A("PJ_01"),
            SecsItem.A("ProcessJob"),
            SecsItem.A("CREATE_JOB"),
            SecsItem.L(SecsItem.L(SecsItem.A("START_METHOD"), SecsItem.Bool(true)))));

        ack5[0].GetBytes()[0].ShouldBe((byte)GemHcack.AcknowledgeAsync);
        received[1].ObjectSpecifier.ShouldBe("PJ_01");
        received[1].ObjectType.ShouldBe("ProcessJob");
        received[1].Parameters["START_METHOD"].GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task MalformedCommandBodies_ThrowFormatException()
    {
        var router = new GemRemoteCommandRouter();

        await Should.ThrowAsync<FormatException>(() => router.HandleS2F41Async(SecsItem.A("START")));
        await Should.ThrowAsync<FormatException>(() => router.HandleS2F41Async(SecsItem.L(SecsItem.U4(1), SecsItem.L())));
        await Should.ThrowAsync<FormatException>(() => router.HandleS2F49Async(SecsItem.L(SecsItem.U4(1), SecsItem.A("OBJ"))));
    }
}
