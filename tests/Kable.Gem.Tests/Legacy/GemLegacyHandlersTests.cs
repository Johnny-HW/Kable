namespace Kable.Gem.Tests.Legacy;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Commands;
using Kable.Gem.Dialects;
using Kable.Gem.Legacy;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemLegacyHandlersTests
{
    public static TheoryData<SecsItem, byte> S2F21ValidCases() => new()
    {
        { SecsItem.A("START"), (byte)GemCmda.Done },
        { SecsItem.B(1), (byte)GemCmda.Done },
        { SecsItem.U1(2), (byte)GemCmda.Done },
        { SecsItem.B(0x0A), (byte)GemCmda.Done },
        { SecsItem.A("BUSY"), (byte)GemCmda.CannotPerformNow },
        { SecsItem.A("INVALID"), (byte)GemCmda.InvalidData },
        { SecsItem.A("MISSING"), (byte)GemCmda.DoesNotExist },
        { SecsItem.U1(99), (byte)GemCmda.DoesNotExist },
        { SecsItem.A(string.Empty), (byte)GemCmda.InvalidData }
    };

    public static TheoryData<SecsItem?> S2F21MalformedCases() => new()
    {
        (SecsItem?)null,
        SecsItem.U4(1),
        SecsItem.L(),
        SecsItem.B(new byte[] { 1, 2 }),
        SecsItem.B(Array.Empty<byte>()),
        SecsItem.U1(1, 2)
    };

    public static TheoryData<SecsItem, byte> S1F5ValidCases() => new()
    {
        { SecsItem.B(0x01), 0x01 },
        { SecsItem.U1(0x05), 0x05 }
    };

    public static TheoryData<SecsItem?> S1F5MalformedCases() => new()
    {
        (SecsItem?)null,
        SecsItem.A("1"),
        SecsItem.U2(1),
        SecsItem.L(),
        SecsItem.B(new byte[] { 1, 2 }),
        SecsItem.B(Array.Empty<byte>()),
        SecsItem.U1(1, 2)
    };

    [Theory]
    [MemberData(nameof(S2F21ValidCases))]
    public async Task HandleS2F21Async_DispatchesAsciiBinaryAndU1AndMapsCmda(SecsItem rcmd, byte expectedCmda)
    {
        var router = new GemRemoteCommandRouter();
        router.RegisterHandler("START", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge)));
        router.RegisterHandler("1", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge)));
        router.RegisterHandler("2", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.AcknowledgeAsync)));
        router.RegisterHandler("0x0A", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge)));
        router.RegisterHandler("BUSY", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.CannotPerformNow)));
        router.RegisterHandler("INVALID", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.InvalidParameter)));

        SecsItem reply = await router.HandleS2F21Async(rcmd);

        reply.Format.ShouldBe(SecsItemFormat.Binary);
        reply.GetBytes().ToArray().ShouldHaveSingleItem();
        reply.GetBytes()[0].ShouldBe(expectedCmda);
    }

    [Theory]
    [MemberData(nameof(S2F21MalformedCases))]
    public async Task HandleS2F21Async_ThrowsFormatExceptionOnMalformedBody(SecsItem? badBody)
    {
        var router = new GemRemoteCommandRouter();
        await Should.ThrowAsync<FormatException>(() => router.HandleS2F21Async(badBody));
    }

    [Theory]
    [MemberData(nameof(S1F5ValidCases))]
    public void HandleS1F5_AcceptsBinaryAndU1AndInvokesRegisteredProvider(SecsItem sfcdItem, byte expectedSfcd)
    {
        var handlers = new GemLegacyHandlers(
            (_, _, _, _, _) => Task.FromResult(true),
            static () => new GemDialectOptions());

        SecsItem defaultReply = handlers.HandleS1F5(sfcdItem);
        defaultReply.Format.ShouldBe(SecsItemFormat.List);
        defaultReply.Count.ShouldBe(0);

        byte capturedSfcd = 0;
        handlers.RegisterFormattedStatusProvider(sfcd =>
        {
            capturedSfcd = sfcd;
            return SecsItem.L(SecsItem.U1(sfcd), SecsItem.A("READY"));
        });

        SecsItem populated = handlers.HandleS1F5(sfcdItem);
        capturedSfcd.ShouldBe(expectedSfcd);
        populated.Count.ShouldBe(2);
        populated[0].GetU1().ShouldBe(expectedSfcd);
        populated[1].GetString().ShouldBe("READY");

        handlers.ClearFormattedStatusProvider();
        handlers.HandleS1F5(sfcdItem).Count.ShouldBe(0);
    }

    [Theory]
    [MemberData(nameof(S1F5MalformedCases))]
    public void HandleS1F5_ThrowsFormatExceptionOnMalformedSfcd(SecsItem? badBody)
    {
        var handlers = new GemLegacyHandlers((_, _, _, _, _) => Task.FromResult(true));
        Should.Throw<FormatException>(() => handlers.HandleS1F5(badBody));
    }

    [Theory]
    [InlineData(GemIdFormat.U1, SecsItemFormat.U1, true)]
    [InlineData(GemIdFormat.U2, SecsItemFormat.U2, false)]
    [InlineData(GemIdFormat.I2, SecsItemFormat.I2, true)]
    [InlineData(GemIdFormat.I4, SecsItemFormat.I4, false)]
    [InlineData(GemIdFormat.Ascii, SecsItemFormat.Ascii, true)]
    public async Task SendDiscreteVariableDataAsync_EncodesS6F3WithDynamicDialect(
        GemIdFormat idFormat,
        SecsItemFormat expectedWireIdFormat,
        bool replyExpected)
    {
        var dialect = new GemDialectOptions { IdFormat = GemIdFormat.U4 };
        List<(byte Stream, byte Function, SecsItem? Body, bool ReplyExpected)> sent = [];
        var handlers = new GemLegacyHandlers(
            (s, f, body, w, _) =>
            {
                sent.Add((s, f, body, w));
                return Task.FromResult(true);
            },
            () => dialect);

        dialect.IdFormat = idFormat;
        GemDiscreteDataSet[] dataSets =
        [
            new(11u, [SecsItem.F8(12.5), SecsItem.A("WAFER_01")]),
            new(12u, [SecsItem.U2(7)])
        ];

        (await handlers.SendDiscreteVariableDataAsync(50u, dataSets, replyExpected)).ShouldBeTrue();

        var msg = sent.ShouldHaveSingleItem();
        msg.Stream.ShouldBe((byte)6);
        msg.Function.ShouldBe((byte)3);
        msg.ReplyExpected.ShouldBe(replyExpected);
        SecsItem body = msg.Body!;
        body.Count.ShouldBe(3);
        body[0].GetU4().ShouldBe(1u);
        body[1].Format.ShouldBe(expectedWireIdFormat);
        body[2].Count.ShouldBe(2);
        body[2][0][0].Format.ShouldBe(expectedWireIdFormat);
        body[2][0][1][0].GetF8().ShouldBe(12.5);
        body[2][0][1][1].GetString().ShouldBe("WAFER_01");
        body[2][1][1][0].GetU2().ShouldBe((ushort)7);
    }

    [Theory]
    [InlineData(0x02, GemIdFormat.U2, SecsItemFormat.U2, true)]
    [InlineData(0x10, GemIdFormat.I2, SecsItemFormat.I2, false)]
    [InlineData(0xFF, GemIdFormat.Ascii, SecsItemFormat.Ascii, true)]
    public async Task SendFormattedVariableDataAsync_EncodesS6F9WithPfcdDataIdCeidAndDataSets(
        byte pfcd,
        GemIdFormat idFormat,
        SecsItemFormat expectedWireIdFormat,
        bool replyExpected)
    {
        var dialect = new GemDialectOptions { IdFormat = idFormat };
        List<(byte Stream, byte Function, SecsItem? Body, bool ReplyExpected)> sent = [];
        var handlers = new GemLegacyHandlers(
            (s, f, body, w, _) =>
            {
                sent.Add((s, f, body, w));
                return Task.FromResult(true);
            },
            () => dialect);

        SecsItem[] dataSets = [SecsItem.L(SecsItem.A("LOT1"), SecsItem.U1(3))];
        (await handlers.SendFormattedVariableDataAsync(pfcd, 77u, dataSets, replyExpected)).ShouldBeTrue();

        var msg = sent.ShouldHaveSingleItem();
        msg.Stream.ShouldBe((byte)6);
        msg.Function.ShouldBe((byte)9);
        msg.ReplyExpected.ShouldBe(replyExpected);
        SecsItem body = msg.Body!;
        body.Count.ShouldBe(4);
        body[0].GetBytes()[0].ShouldBe(pfcd);
        body[1].GetU4().ShouldBe(1u);
        body[2].Format.ShouldBe(expectedWireIdFormat);
        body[3].Items.ShouldHaveSingleItem();
        body[3][0][0].GetString().ShouldBe("LOT1");
    }

    [Fact]
    public async Task LegacyHandlers_TransportConstructorAndCancellation_WorkCleanly()
    {
        await using var transport = new CapturingTransport();
        var handlers = new GemLegacyHandlers(transport, GemFabProfiles.Fab200mmLegacy().Dialect);

        (await handlers.SendDiscreteVariableDataAsync(100u, [new(200u, [SecsItem.U1(1)])])).ShouldBeTrue();
        (await handlers.SendFormattedVariableDataAsync(3, 101u, [SecsItem.A("ROW")])).ShouldBeTrue();
        transport.Sent.Count.ShouldBe(2);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() =>
            handlers.SendDiscreteVariableDataAsync(100u, [], ct: cts.Token));
        await Should.ThrowAsync<OperationCanceledException>(() =>
            handlers.SendFormattedVariableDataAsync(1, 100u, [], ct: cts.Token));
    }

    private sealed class CapturingTransport : IGemTransport
    {
        public bool IsSelected => true;
        public ushort DeviceId => 1;
        public List<(byte Stream, byte Function, SecsItem? Body, bool ReplyExpected)> Sent { get; } = [];

        public event EventHandler<HsmsMessage>? PrimaryMessageReceived
        {
            add { }
            remove { }
        }

        public event EventHandler<bool>? SelectedChanged
        {
            add { }
            remove { }
        }

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<HsmsMessage?> SendPrimaryAsync(
            byte stream,
            byte function,
            SecsItem? body = null,
            bool replyExpected = true,
            CancellationToken ct = default)
        {
            Sent.Add((stream, function, body, replyExpected));
            return Task.FromResult<HsmsMessage?>(null);
        }

        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
