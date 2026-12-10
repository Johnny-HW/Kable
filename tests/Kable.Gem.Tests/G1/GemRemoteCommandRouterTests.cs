namespace Kable.Gem.Tests.G1;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Commands;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Xunit;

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

        Assert.True(router.HasHandler("PP-SELECT"));

        // Valid command
        SecsItem okAck = await router.HandleS2F41Async(SecsItem.L(
            SecsItem.A("PP-SELECT"),
            SecsItem.L(
                SecsItem.L(SecsItem.A("PPID"), SecsItem.A("RECIPE_A")),
                SecsItem.L(SecsItem.A("PORT"), SecsItem.U1(1)))));

        Assert.Equal((byte)GemHcack.Acknowledge, okAck[0].GetBytes()[0]);
        Assert.Equal(0, okAck[1].Count);
        Assert.NotNull(captured);
        Assert.Equal("PP-SELECT", captured!.Command);
        Assert.Equal("RECIPE_A", captured.Parameters["PPID"].GetString());
        Assert.Equal((byte)1, captured.Parameters["PORT"].GetU1());

        // Parameter validation failure -> HCACK 3 + CPACK list
        SecsItem errAck = await router.HandleS2F41Async(SecsItem.L(
            SecsItem.A("PP-SELECT"),
            SecsItem.L(SecsItem.L(SecsItem.A("PPID"), SecsItem.A(string.Empty)))));

        Assert.Equal((byte)GemHcack.InvalidParameter, errAck[0].GetBytes()[0]);
        Assert.Single(errAck[1].Items);
        Assert.Equal("PPID", errAck[1][0][0].GetString());
        Assert.Equal((byte)2, errAck[1][0][1].GetBytes()[0]);

        // Unregistered command -> HCACK 1
        SecsItem unknownAck = await router.HandleS2F41Async(SecsItem.L(SecsItem.A("UNKNOWN"), SecsItem.L()));
        Assert.Equal((byte)GemHcack.InvalidCommand, unknownAck[0].GetBytes()[0]);

        Assert.True(router.UnregisterHandler("PP-SELECT"));
        Assert.False(router.HasHandler("PP-SELECT"));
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

        Assert.Equal((byte)GemHcack.AcknowledgeAsync, ack4[0].GetBytes()[0]);
        Assert.Equal("CARRIER_01", received[0].ObjectSpecifier);
        Assert.Null(received[0].ObjectType);
        Assert.Equal(2, received[0].Parameters["SLOTS"].Count);

        // 5-element S2F49: <DATAID, OBJSPEC, OBJTYPE, RCMD, PARAMS>
        SecsItem ack5 = await router.HandleS2F49Async(SecsItem.L(
            SecsItem.U4(11),
            SecsItem.A("PJ_01"),
            SecsItem.A("ProcessJob"),
            SecsItem.A("CREATE_JOB"),
            SecsItem.L(SecsItem.L(SecsItem.A("START_METHOD"), SecsItem.Bool(true)))));

        Assert.Equal((byte)GemHcack.AcknowledgeAsync, ack5[0].GetBytes()[0]);
        Assert.Equal("PJ_01", received[1].ObjectSpecifier);
        Assert.Equal("ProcessJob", received[1].ObjectType);
        Assert.True(received[1].Parameters["START_METHOD"].GetBoolean());
    }

    [Fact]
    public async Task MalformedCommandBodies_ThrowFormatException()
    {
        var router = new GemRemoteCommandRouter();

        await Assert.ThrowsAsync<FormatException>(() => router.HandleS2F41Async(SecsItem.A("START")));
        await Assert.ThrowsAsync<FormatException>(() => router.HandleS2F41Async(SecsItem.L(SecsItem.U4(1), SecsItem.L())));
        await Assert.ThrowsAsync<FormatException>(() => router.HandleS2F49Async(SecsItem.L(SecsItem.U4(1), SecsItem.A("OBJ"))));
    }
}
