namespace Kable.Gem.Tests.Legacy;

using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Gem.Abstractions;
using Kable.Gem.Commands;
using Kable.Gem.Dialects;
using Kable.Gem.Host;
using Kable.Gem.Legacy;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Gem.Recipes;
using Kable.Gem.Tests.Acceptance;
using Kable.Gem.Transports;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs1;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class Gem200LegacyLoopbackTests
{
    public enum TransportKind { Hsms = 0, Secs1 = 1 }

    public static TheoryData<TransportKind, GemIdFormat> LegacyMatrix()
    {
        var data = new TheoryData<TransportKind, GemIdFormat>();
        GemIdFormat[] formats = [GemIdFormat.U1, GemIdFormat.U2, GemIdFormat.I2, GemIdFormat.I4, GemIdFormat.U4, GemIdFormat.Ascii];
        foreach (TransportKind transport in Enum.GetValues<TransportKind>())
        {
            foreach (GemIdFormat idFormat in formats)
            {
                data.Add(transport, idFormat);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(LegacyMatrix))]
    public async Task Legacy200mmLoopback_EndToEnd_SucceedsAcrossTransportsAndIdFormats(
        TransportKind transportKind,
        GemIdFormat idFormat)
    {
        GemOptions options = GemFabProfiles.Fab200mmLegacy();
        options.DeviceId = 1;
        GemModelDocument doc = await LoadLegacyTemplateAsync();

        await using var pair = await LoopbackPair.CreateAndConnectAsync(
            transportKind,
            options,
            configureEngine: engine =>
            {
                _ = GemModelApplier.Apply(doc, engine);
                engine.Options.Dialect.IdFormat = idFormat;
                engine.Commands.RegisterHandler("1", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge)));
                engine.Legacy.RegisterFormattedStatusProvider(sfcd => SecsItem.L(SecsItem.B(sfcd), SecsItem.A("READY")));
            },
            configureHost: host => host.Dialect.IdFormat = idFormat);

        GemEstablishCommResult est = await pair.Host.EstablishCommAsync();
        est.Accepted.ShouldBeTrue();
        est.ModelName.ShouldBe("KABLE-FAB200-LEGACY-EQ");
        est.SoftwareRevision.ShouldBe("1.0.0");
        (await pair.Host.RequestOfflineAsync()).ShouldBe((byte)0);
        (await pair.Host.RequestOnlineAsync()).ShouldBe((byte)0);
        pair.Engine.State.IsOnline.ShouldBeTrue();

        SecsItem s1f6 = await pair.Host.RequestFormattedStatusS1F5Async(0x03);
        s1f6[0].GetBytes()[0].ShouldBe((byte)0x03);
        s1f6[1].GetString().ShouldBe("READY");
        (await pair.Host.SendLegacyRemoteCommandS2F21Async("START")).ShouldBe((byte)GemCmda.Done);
        (await pair.Host.SendLegacyRemoteCommandS2F21Async((byte)1)).ShouldBe((byte)GemCmda.Done);
        (await pair.Host.SendLegacyRemoteCommandS2F21Async("UNKNOWN")).ShouldBe((byte)GemCmda.DoesNotExist);

        uint rawCeid = idFormat == GemIdFormat.U1 ? 50u : 510u;
        uint rawDsid = idFormat == GemIdFormat.U1 ? 10u : 600u;
        GemId expectedCeid = ExpectedWireId(rawCeid, idFormat);
        GemId expectedDsid = ExpectedWireId(rawDsid, idFormat);

        (await pair.Engine.Legacy.SendDiscreteVariableDataAsync(
            rawCeid, [new GemDiscreteDataSet(rawDsid, [SecsItem.F8(12.5), SecsItem.A("W01")])])).ShouldBeTrue();
        await GemAcceptancePair.WaitUntilAsync(() => pair.Host.ReceivedDiscreteData.Count == 1);
        GemHostDiscreteVariableData s6f3 = pair.Host.ReceivedDiscreteData.ShouldHaveSingleItem();
        s6f3.Ceid.ShouldBe(expectedCeid);
        GemHostDiscreteDataSet ds = s6f3.DataSets.ShouldHaveSingleItem();
        ds.Dsid.ShouldBe(expectedDsid);
        ds.Values[0].GetF8().ShouldBe(12.5);
        ds.Values[1].GetString().ShouldBe("W01");

        (await pair.Engine.Legacy.SendFormattedVariableDataAsync(
            0x02, rawCeid, [SecsItem.L(SecsItem.A("LOT_1"), SecsItem.U2(7))])).ShouldBeTrue();
        await GemAcceptancePair.WaitUntilAsync(() => pair.Host.ReceivedFormattedData.Count == 1);
        GemHostFormattedVariableData s6f9 = pair.Host.ReceivedFormattedData.ShouldHaveSingleItem();
        s6f9.Pfcd.ShouldBe((byte)0x02);
        s6f9.Ceid.ShouldBe(expectedCeid);
        s6f9.DataSets[0][0].GetString().ShouldBe("LOT_1");
        s6f9.DataSets[0][1].GetU2().ShouldBe((ushort)7);

        byte[] uploadBytes = [0x01, 0x02, 0x03, 0x04];
        await pair.Engine.Recipes.Store.SaveAsync(new GemRecipe("EQ_UP_01", uploadBytes));
        GemRecipeTransferResult uploadOk = await pair.Engine.UploadRecipeToHostAsync("EQ_UP_01", sendInquire: true);
        uploadOk.Accepted.ShouldBeTrue();
        uploadOk.GrantCode.ShouldBe((byte)0);
        uploadOk.AckCode.ShouldBe((byte)0);
        (pair.Host.TryGetUploadedRecipe("EQ_UP_01", out GemRecipe? uploaded)).ShouldBeTrue();
        uploaded!.Body.ToArray().ShouldBe(uploadBytes);

        pair.Host.HostRecipeGrant = 1;
        GemRecipeTransferResult uploadDenied = await pair.Engine.UploadRecipeToHostAsync("EQ_UP_01", sendInquire: true);
        uploadDenied.Accepted.ShouldBeFalse();
        uploadDenied.GrantCode.ShouldBe((byte)1);
        uploadDenied.AckCode.ShouldBeNull();

        byte[] downloadBytes = [0xAA, 0xBB, 0xCC, 0xDD];
        pair.Host.RegisterHostRecipe("HOST_DN_01", downloadBytes);
        GemRecipeDownloadResult downloadOk = await pair.Engine.DownloadRecipeFromHostAsync("HOST_DN_01", saveToStore: true);
        downloadOk.Found.ShouldBeTrue();
        downloadOk.Saved.ShouldBeTrue();
        downloadOk.AckCode.ShouldBe((byte)0);
        GemRecipe? stored = await pair.Engine.Recipes.Store.LoadAsync("HOST_DN_01");
        stored.ShouldNotBeNull();
        stored!.Body.ToArray().ShouldBe(downloadBytes);
    }

    [Theory]
    [InlineData(TransportKind.Hsms, false)]
    [InlineData(TransportKind.Hsms, true)]
    [InlineData(TransportKind.Secs1, false)]
    [InlineData(TransportKind.Secs1, true)]
    public async Task LegacyMessages_WhenEnableLegacyMessagesIsFalse_ReturnS9F5(
        TransportKind transportKind,
        bool useFab300)
    {
        GemOptions options = useFab300 ? GemFabProfiles.Fab300mm() : GemFabProfiles.Fab200mm();
        options.DeviceId = 4;
        options.Dialect.EnableLegacyMessages.ShouldBeFalse();

        var s9Errors = new ConcurrentQueue<GemHostS9Error>();
        await using var pair = await LoopbackPair.CreateAndConnectAsync(
            transportKind,
            options,
            configureHost: host => host.S9ErrorReceived += (_, err) => s9Errors.Enqueue(err));

        await pair.Host.SendRawAsync(1, 5, SecsItem.B(0x01), replyExpected: false);
        await pair.Host.SendRawAsync(2, 21, SecsItem.A("START"), replyExpected: false);
        await GemAcceptancePair.WaitUntilAsync(() => s9Errors.Count >= 2);

        GemHostS9Error[] errors = [.. s9Errors];
        errors.Length.ShouldBe(2);
        errors.ShouldAllBe(e => e.Function == (byte)5);
        errors.Any(e => e.OffendingHeader is { Stream: 1, Function: 5 }).ShouldBeTrue();
        errors.Any(e => e.OffendingHeader is { Stream: 2, Function: 21 }).ShouldBeTrue();
    }

    private static GemId ExpectedWireId(uint rawId, GemIdFormat format)
        => format == GemIdFormat.Ascii ? new GemId(rawId.ToString(CultureInfo.InvariantCulture)) : new GemId(rawId);

    private static async Task<GemModelDocument> LoadLegacyTemplateAsync()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "schemas", "templates", "fab200mm-legacy.gem-model.yaml");
            if (File.Exists(candidate))
            {
                return await GemModelYamlLoader.LoadFromFileAsync(candidate);
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException("Could not locate schemas/templates/fab200mm-legacy.gem-model.yaml.");
    }

    private sealed class LoopbackPair(IGemTransport eqTransport, GemEngine engine, GemHostSimulator host, params IAsyncDisposable[] extras)
        : IAsyncDisposable
    {
        public IGemTransport EquipmentTransport => eqTransport;
        public GemEngine Engine => engine;
        public GemHostSimulator Host => host;

        public static async Task<LoopbackPair> CreateAndConnectAsync(
            TransportKind kind,
            GemOptions options,
            Action<GemEngine>? configureEngine = null,
            Action<GemHostSimulator>? configureHost = null)
        {
            if (kind == TransportKind.Hsms)
            {
                var server = new HsmsServerGemTransport(new HsmsOptions
                {
                    Host = "127.0.0.1", Port = 0, SessionId = options.DeviceId,
                    T3ReplyTimeout = TimeSpan.FromSeconds(5), T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
                });
                var hsmsEngine = new GemEngine(server, options, ownsTransport: false);
                configureEngine?.Invoke(hsmsEngine);
                await hsmsEngine.StartAsync();

                var hsmsHost = new GemHostSimulator(new HsmsOptions
                {
                    Host = "127.0.0.1", Port = server.Server.Port, SessionId = options.DeviceId,
                    T3ReplyTimeout = TimeSpan.FromSeconds(5), T5ConnectSeparation = TimeSpan.Zero
                });
                configureHost?.Invoke(hsmsHost);
                await GemAcceptancePair.ConnectAndWaitAsync(hsmsEngine, hsmsHost);
                return new LoopbackPair(server, hsmsEngine, hsmsHost);
            }

            var eqConn = new FaultInjectionConnectionContext();
            var hostConn = new PeerFaultConnectionContext(eqConn);
            var eqSecs1 = new Secs1GemTransport(
                eqConn,
                new Secs1Options { DeviceId = options.DeviceId, IsMaster = false, T3ReplyTimeout = TimeSpan.FromSeconds(5) });
            var hostSecs1 = new Secs1GemTransport(
                hostConn,
                new Secs1Options { DeviceId = options.DeviceId, IsMaster = true, T3ReplyTimeout = TimeSpan.FromSeconds(5) });
            var secs1Engine = new GemEngine(eqSecs1, options, ownsTransport: false);
            configureEngine?.Invoke(secs1Engine);
            await secs1Engine.StartAsync();

            var secs1Host = new GemHostSimulator(new Secs1HostClientAdapter(hostSecs1), ownsClient: true);
            configureHost?.Invoke(secs1Host);
            await GemAcceptancePair.ConnectAndWaitAsync(secs1Engine, secs1Host);
            return new LoopbackPair(eqSecs1, secs1Engine, secs1Host, hostConn, eqConn);
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Engine.DisposeAsync();
            await EquipmentTransport.DisposeAsync();
            foreach (IAsyncDisposable extra in extras)
            {
                await extra.DisposeAsync();
            }
        }
    }

    private sealed class Secs1HostClientAdapter(IGemTransport transport) : IHsmsClient
    {
        public bool IsConnected => transport.IsSelected;
        public bool IsSelected => transport.IsSelected;
        public ushort SessionId => transport.DeviceId;
        public event EventHandler<HsmsMessage>? PrimaryMessageReceived
        {
            add => transport.PrimaryMessageReceived += value;
            remove => transport.PrimaryMessageReceived -= value;
        }
        public Task ConnectAsync(CancellationToken ct = default) => transport.StartAsync(ct);
        public Task DisconnectAsync(CancellationToken ct = default) => transport.StopAsync(ct);
        public Task<HsmsMessage?> SendPrimaryAsync(byte stream, byte function, SecsItem? body = null, bool replyExpected = true, CancellationToken ct = default)
            => transport.SendPrimaryAsync(stream, function, body, replyExpected, ct);
        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default) => transport.ReplyAsync(primary, body, ct);
        public Task LinktestAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => transport.DisposeAsync();
    }

    private sealed class PeerFaultConnectionContext(FaultInjectionConnectionContext inner) : IConnectionContext
    {
        public string ConnectionId => $"{inner.ConnectionId}-peer";
        public string EndpointDescription => inner.EndpointDescription;
        public PipeReader Input => inner.PeerInput;
        public PipeWriter Output => inner.PeerOutput;
        public CancellationToken ConnectionClosed => inner.ConnectionClosed;
        public void Abort(string reason) => inner.Abort(reason);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
