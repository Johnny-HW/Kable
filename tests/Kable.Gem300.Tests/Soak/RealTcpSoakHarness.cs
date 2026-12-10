namespace Kable.Gem300.Tests.Soak;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Engine;
using Kable.Gem;
using Kable.Gem.Host;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Gem.Spooling;
using Kable.Gem.States;
using Kable.Gem.Transports;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Gem300.E90;
using Kable.Gem300.E94;
using Kable.Gem300.Host;
using Kable.Gem300.Tests.Acceptance;
using Kable.Gem300.Tracking;
using Kable.Hsms;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Kable.Transports;

internal sealed class AbortableTcpConnectionFactory : IConnectionFactory
{
    private readonly TcpConnectionFactory _inner;
    private readonly object _sync = new();
    private IConnectionContext? _activeConnection;

    public AbortableTcpConnectionFactory(string host, int port, TcpTransportOptions? options = null)
    {
        _inner = new TcpConnectionFactory(host, port, options ?? new TcpTransportOptions());
    }

    public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        IConnectionContext connection = await _inner.ConnectAsync(ct);
        lock (_sync)
        {
            _activeConnection = connection;
        }

        return connection;
    }

    public void AbortActiveConnection(string reason)
    {
        IConnectionContext? connection;
        lock (_sync)
        {
            connection = _activeConnection;
            _activeConnection = null;
        }

        connection?.Abort(reason);
    }
}

internal sealed class RealTcpGem300Rig : IAsyncDisposable
{
    public const uint SoakSeqDvid = 3901;
    public const uint SoakReportId = 199;
    public const uint SoakStepCeid = 5901;
    public const uint ChamberAlarmId = 9001;

    private readonly string _tempDir;
    private int _disposed;

    private RealTcpGem300Rig(
        string tempDir,
        string dbPath,
        ushort deviceId,
        HsmsServerGemTransport transport,
        SqliteGemSpoolStore spoolStore,
        GemEngine gem,
        Gem300Engine equipment)
    {
        _tempDir = tempDir;
        DatabasePath = dbPath;
        DeviceId = deviceId;
        Transport = transport;
        SpoolStore = spoolStore;
        Gem = gem;
        Equipment = equipment;
    }

    public string DatabasePath { get; }
    public string WalPath => DatabasePath + "-wal";
    public ushort DeviceId { get; }
    public HsmsServerGemTransport Transport { get; }
    public SqliteGemSpoolStore SpoolStore { get; }
    public GemEngine Gem { get; }
    public Gem300Engine Equipment { get; }
    public int Port => Transport.Server.Port;

    public static async Task<RealTcpGem300Rig> CreateAsync(int maxSpoolCount = 4000)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "kable-gem300-real-soak", Guid.NewGuid().ToString("N"));
        string dbPath = Path.Combine(tempDir, "gem300_soak.db");

        GemModelDocument doc = await Gem300AcceptancePair.LoadFabModelAsync();
        ushort deviceId = doc.DeviceId ?? 10;

        var serverHsms = new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = deviceId,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5)
        };

        GemOptions gemOptions = doc.ToGemOptions();
        gemOptions.SpoolDatabasePath = dbPath;
        gemOptions.MaxSpoolCount = maxSpoolCount;
        gemOptions.EstablishCommDelay = TimeSpan.FromMilliseconds(50);

        var transport = new HsmsServerGemTransport(serverHsms);
        var spoolStore = new SqliteGemSpoolStore(gemOptions);
        var gem = new GemEngine(transport, gemOptions, spoolStore, ownsTransport: false);
        var gem300Options = new Gem300Options();
        gem300Options.E87.BypassCarrierIdVerification = true;
        gem300Options.E87.BypassSlotMapVerification = true;
        gem300Options.E87.AutoProceedOnIdVerified = false;
        gem300Options.E40.MaxQueueCapacity = 1024;
        gem300Options.E94.MaxQueueCapacity = 1024;

        var equipment = new Gem300Engine(gem, gem300Options, ownsGemEngine: false);
        _ = equipment.ApplyModel(doc);

        gem.Variables.RegisterDvid(SoakSeqDvid, "SoakSeq", SecsItemFormat.U4);
        gem.Events.RegisterEvent(new GemEventDefinition(SoakStepCeid, "SoakStep"));
        gem.Events.DefineReports([new GemReportDefinition(SoakReportId, [SoakSeqDvid])]);
        gem.Events.LinkEventReports([(SoakStepCeid, [SoakReportId])]);

        await equipment.StartAsync();
        return new RealTcpGem300Rig(tempDir, dbPath, deviceId, transport, spoolStore, gem, equipment);
    }

    public (Gem300HostSimulator Host, AbortableTcpConnectionFactory TcpFactory) CreateHost(TimeSpan? linktestInterval = null)
    {
        var tcpFactory = new AbortableTcpConnectionFactory(
            "127.0.0.1",
            Port,
            new TcpTransportOptions { ConnectTimeout = TimeSpan.FromSeconds(5) });
        var codec = new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(5));
        var session = new KableSession<HsmsMessage>(tcpFactory, codec);
        var hsmsOptions = new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = Port,
            SessionId = DeviceId,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T5ConnectSeparation = TimeSpan.Zero,
            T6ControlTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
            LinktestInterval = linktestInterval ?? TimeSpan.Zero
        };

        var host = new Gem300HostSimulator(new HsmsClient(session, hsmsOptions), ownsClient: true);
        return (host, tcpFactory);
    }

    public static async Task EnsureHostOnlineWithSpoolingAsync(GemEngine eqGem, Gem300HostSimulator host)
    {
        await Gem300AcceptancePair.ConnectAndWaitAsync(eqGem, host.Gem, waitCommunicating: true, TimeSpan.FromSeconds(10));
        if (!eqGem.State.IsOnline)
        {
            byte offlineAck = await host.Gem.RequestOfflineAsync();
            if (offlineAck != 0)
            {
                throw new InvalidOperationException($"S1F15 RequestOffline failed with OFLACK={offlineAck}.");
            }

            byte onlineAck = await host.Gem.RequestOnlineAsync();
            if (onlineAck != 0)
            {
                throw new InvalidOperationException($"S1F17 RequestOnline failed with ONLACK={onlineAck}.");
            }
        }

        GemSpoolConfigResult spoolCfg = await host.Gem.ConfigureSpoolingAsync([(6, [11]), (5, [1])]);
        if (!spoolCfg.Accepted)
        {
            throw new InvalidOperationException($"S2F43 ConfigureSpooling failed with RSPACK={spoolCfg.RspAck}.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await Equipment.DisposeAsync();
        await Gem.DisposeAsync();
        await SpoolStore.DisposeAsync();
        await Transport.DisposeAsync();

        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
