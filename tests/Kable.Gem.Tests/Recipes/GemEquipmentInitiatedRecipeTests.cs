namespace Kable.Gem.Tests.Recipes;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Gem.Abstractions;
using Kable.Gem.Host;
using Kable.Gem.Recipes;
using Kable.Gem.Routing;
using Kable.Gem.Transports;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs1;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Xunit;

public sealed class GemEquipmentInitiatedRecipeTests
{
    public enum RecipeTransportKind { Hsms = 0, Secs1 = 1 }

    [Theory]
    [InlineData(RecipeTransportKind.Hsms, (byte)0, true)]
    [InlineData(RecipeTransportKind.Secs1, (byte)0, true)]
    [InlineData(RecipeTransportKind.Hsms, (byte)0, false)]
    [InlineData(RecipeTransportKind.Secs1, (byte)0, false)]
    [InlineData(RecipeTransportKind.Hsms, (byte)1, true)]
    [InlineData(RecipeTransportKind.Hsms, (byte)2, true)]
    [InlineData(RecipeTransportKind.Hsms, (byte)3, true)]
    [InlineData(RecipeTransportKind.Secs1, (byte)4, true)]
    [InlineData(RecipeTransportKind.Secs1, (byte)5, true)]
    public async Task UploadRecipeToHostAsync_S7F1GrantAndDeny_HandlesPpgntAndUploadOverBothTransports(
        RecipeTransportKind kind,
        byte hostGrant,
        bool sendInquire)
    {
        await using var harness = await CreateHarnessAsync(kind);
        harness.Host.HostRecipeGrant = hostGrant;

        byte[] body = [0x10, 0x20, 0x30, 0x40];
        var store = new InMemoryGemRecipeStore();
        await store.SaveAsync(new GemRecipe("EQ_RCP_01", body));
        var manager = new GemRecipeManager(store);

        GemRecipeTransferResult result = await manager.UploadRecipeToHostAsync(
            harness.EquipmentTransport,
            "EQ_RCP_01",
            sendInquire);

        bool expectAccepted = !sendInquire || hostGrant == 0;
        Assert.Equal(expectAccepted, result.Accepted);
        Assert.Equal(sendInquire ? hostGrant : null, result.GrantCode);
        Assert.Equal(expectAccepted ? (byte)0 : null, result.AckCode);
        Assert.Equal(sendInquire, harness.HasFunction(1));
        Assert.Equal(expectAccepted, harness.HasFunction(3));
        Assert.Equal(expectAccepted, harness.Host.TryGetUploadedRecipe("EQ_RCP_01", out GemRecipe? uploaded));
        if (expectAccepted)
        {
            Assert.Equal(body, uploaded!.Body.ToArray());
        }
    }

    [Theory]
    [InlineData(RecipeTransportKind.Hsms, true)]
    [InlineData(RecipeTransportKind.Hsms, false)]
    [InlineData(RecipeTransportKind.Secs1, true)]
    [InlineData(RecipeTransportKind.Secs1, false)]
    public async Task DownloadRecipeFromHostAsync_S7F5S7F6_HandlesFoundAndMissingRecipes(
        RecipeTransportKind kind,
        bool saveToStore)
    {
        await using var harness = await CreateHarnessAsync(kind);
        byte[] expectedBody = [0xAA, 0xBB, 0xCC, 0xDD, 0xEE];
        harness.Host.RegisterHostRecipe("HOST_RCP_01", expectedBody);

        var store = new InMemoryGemRecipeStore();
        var manager = new GemRecipeManager(store);

        GemRecipeDownloadResult found = await manager.DownloadRecipeFromHostAsync(
            harness.EquipmentTransport,
            "HOST_RCP_01",
            saveToStore);

        Assert.True(found.Found);
        Assert.Equal(saveToStore, found.Saved);
        Assert.Equal(saveToStore ? (byte)0 : null, found.AckCode);
        Assert.Equal("HOST_RCP_01", found.Recipe!.Ppid);
        Assert.Equal(expectedBody, found.Recipe.Body.ToArray());
        Assert.Equal(saveToStore, await store.ExistsAsync("HOST_RCP_01"));

        GemRecipeDownloadResult missing = await manager.DownloadRecipeFromHostAsync(
            harness.EquipmentTransport,
            "MISSING_RCP",
            saveToStore);

        Assert.False(missing.Found);
        Assert.False(missing.Saved);
        Assert.Null(missing.Recipe);
        Assert.Null(missing.AckCode);
    }

    [Theory]
    [InlineData(4L, true, false, false, (byte)2)]
    [InlineData(64L, false, true, false, (byte)1)]
    [InlineData(64L, true, true, true, (byte)0)]
    public async Task DownloadRecipeFromHostAsync_EnforcesSizeAndOverwritePolicies(
        long maxRecipeSizeBytes,
        bool allowOverwrite,
        bool preExisting,
        bool expectedSaved,
        byte expectedAckCode)
    {
        await using var harness = await CreateHarnessAsync(RecipeTransportKind.Hsms);
        byte[] hostBytes = [1, 2, 3, 4, 5, 6];
        byte[] existingBytes = [9, 9];
        harness.Host.RegisterHostRecipe("POLICY_RCP", hostBytes);

        var store = new InMemoryGemRecipeStore();
        if (preExisting)
        {
            await store.SaveAsync(new GemRecipe("POLICY_RCP", existingBytes));
        }

        var manager = new GemRecipeManager(store, maxRecipeSizeBytes, allowOverwrite);
        GemRecipeDownloadResult result = await manager.DownloadRecipeFromHostAsync(
            harness.EquipmentTransport,
            "POLICY_RCP",
            saveToStore: true);

        Assert.True(result.Found);
        Assert.Equal(expectedSaved, result.Saved);
        Assert.Equal(expectedAckCode, result.AckCode);

        GemRecipe? stored = await store.LoadAsync("POLICY_RCP");
        byte[]? expectedStored = expectedSaved ? hostBytes : (preExisting ? existingBytes : null);
        Assert.Equal(expectedStored, stored?.Body.ToArray());
    }

    [Fact]
    public async Task UploadRecipeToHostAsync_MissingLocalRecipe_ThrowsKeyNotFoundException()
    {
        await using var harness = await CreateHarnessAsync(RecipeTransportKind.Hsms);
        var manager = new GemRecipeManager(new InMemoryGemRecipeStore());

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            manager.UploadRecipeToHostAsync(harness.EquipmentTransport, "DOES_NOT_EXIST"));
    }

    [Theory]
    [InlineData((byte)0x01, "START", (byte)0x00, (byte)0x00)]
    [InlineData((byte)0x02, "PAUSE", (byte)0x10, (byte)0x02)]
    public async Task HostSimulator_S1F5AndLegacyS2F21Overloads_RoundTripOverHsms(
        byte sfcd,
        string asciiCommand,
        byte binaryCommand,
        byte expectedCmda)
    {
        await using var equipment = new HsmsServerGemTransport(new HsmsOptions
        {
            Host = "127.0.0.1", Port = 0, SessionId = 21, T3ReplyTimeout = TimeSpan.FromSeconds(5), T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
        });
        var router = new GemStreamRouter(expectedDeviceId: 21);
        router.Register(1, 5, msg => SecsItem.L(SecsItem.B(msg.DecodeBody()!.GetBytes()[0]), SecsItem.A("READY")));
        router.Register(2, 21, _ => SecsItem.B(expectedCmda));
        using var attachment = router.Attach(equipment);
        await equipment.StartAsync();

        await using var host = new GemHostSimulator(new HsmsOptions
        {
            Host = "127.0.0.1", Port = equipment.Server.Port, SessionId = 21, T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });
        await host.ConnectAsync();

        SecsItem s1f6 = await host.RequestFormattedStatusS1F5Async(sfcd);
        Assert.Equal(sfcd, s1f6[0].GetBytes()[0]);
        Assert.Equal("READY", s1f6[1].GetString());
        Assert.Equal(expectedCmda, await host.SendLegacyRemoteCommandS2F21Async(asciiCommand));
        Assert.Equal(expectedCmda, await host.SendLegacyRemoteCommandS2F21Async(binaryCommand));
    }

    private static async Task<RecipeTestHarness> CreateHarnessAsync(RecipeTransportKind kind)
    {
        if (kind == RecipeTransportKind.Hsms)
        {
            var server = new HsmsServerGemTransport(new HsmsOptions
            {
                Host = "127.0.0.1", Port = 0, SessionId = 12, T3ReplyTimeout = TimeSpan.FromSeconds(5), T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
            });
            var selectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.SelectedChanged += (_, selected) => { if (selected) selectedTcs.TrySetResult(); };
            await server.StartAsync();
            var client = new HsmsClientGemTransport(new HsmsOptions
            {
                Host = "127.0.0.1", Port = server.Server.Port, SessionId = 12, T3ReplyTimeout = TimeSpan.FromSeconds(5)
            });
            await client.StartAsync();
            await selectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return new RecipeTestHarness(server, client);
        }

        var eqConn = new FaultInjectionConnectionContext();
        var hostConn = new PeerFaultConnectionContext(eqConn);
        var eqTransport = new Secs1GemTransport(eqConn, new Secs1Options { DeviceId = 12, IsMaster = false, T3ReplyTimeout = TimeSpan.FromSeconds(5) });
        var hostTransport = new Secs1GemTransport(hostConn, new Secs1Options { DeviceId = 12, IsMaster = true, T3ReplyTimeout = TimeSpan.FromSeconds(5) });
        await eqTransport.StartAsync();
        await hostTransport.StartAsync();
        return new RecipeTestHarness(eqTransport, hostTransport, hostConn, eqConn);
    }

    private sealed class RecipeTestHarness : IAsyncDisposable
    {
        private readonly IAsyncDisposable[] _extras;
        private readonly ConcurrentQueue<byte> _receivedFunctions = new();

        public IGemTransport EquipmentTransport { get; }
        public IGemTransport HostTransport { get; }
        public GemHostSimulator Host { get; }

        public RecipeTestHarness(IGemTransport eq, IGemTransport host, params IAsyncDisposable[] extras)
        {
            EquipmentTransport = eq;
            HostTransport = host;
            Host = new GemHostSimulator(new TransportHostClient(host), ownsClient: false);
            _extras = extras;
            HostTransport.PrimaryMessageReceived += OnHostPrimaryMessageReceived;
        }

        public bool HasFunction(byte fn) => Array.Exists(_receivedFunctions.ToArray(), x => x == fn);

        private void OnHostPrimaryMessageReceived(object? sender, HsmsMessage msg)
        {
            if (msg.Header.Stream != 7)
            {
                return;
            }

            _receivedFunctions.Enqueue(msg.Header.Function);
            SecsItem? reply = msg.Header.Function switch
            {
                1 => Host.HandleEquipmentS7F1(msg),
                3 => Host.HandleEquipmentS7F3(msg),
                5 => Host.HandleEquipmentS7F5(msg),
                _ => null
            };
            if (reply is not null && msg.Header.WBit)
            {
                _ = HostTransport.ReplyAsync(msg, reply, CancellationToken.None);
            }
        }

        public async ValueTask DisposeAsync()
        {
            HostTransport.PrimaryMessageReceived -= OnHostPrimaryMessageReceived;
            await Host.DisposeAsync();
            await HostTransport.DisposeAsync();
            await EquipmentTransport.DisposeAsync();
            foreach (IAsyncDisposable extra in _extras)
            {
                await extra.DisposeAsync();
            }
        }
    }

    private sealed class TransportHostClient(IGemTransport transport) : IHsmsClient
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
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
