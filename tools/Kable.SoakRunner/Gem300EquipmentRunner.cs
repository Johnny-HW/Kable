namespace Kable.SoakRunner;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Gem.Spooling;
using Kable.Gem.Transports;
using Kable.Gem300;
using Kable.Hsms;
using Kable.Hsms.Secs2;

internal static class Gem300EquipmentRunner
{
    public static async Task RunAsync(
        SoakOptions options,
        string resolvedSpoolDb,
        SoakTelemetry telemetry,
        CancellationToken ct)
    {
        GemModelDocument doc = await Gem300ModelFactory.LoadOrCreateDefaultAsync(options.ModelPath, ct);
        ushort deviceId = doc.DeviceId ?? 10;

        GemOptions gemOptions = doc.ToGemOptions();
        gemOptions.SpoolDatabasePath = resolvedSpoolDb;
        gemOptions.MaxSpoolCount = 10_000;
        gemOptions.EstablishCommDelay = TimeSpan.FromMilliseconds(200);

        var serverHsms = new HsmsOptions
        {
            Host = options.Host,
            Port = options.Port,
            SessionId = deviceId,
            T3ReplyTimeout = TimeSpan.FromSeconds(10),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5)
        };

        await using var transport = new HsmsServerGemTransport(serverHsms);
        await using var spoolStore = new SqliteGemSpoolStore(gemOptions);
        await using var gem = new GemEngine(transport, gemOptions, spoolStore, ownsTransport: false);
        await using var equipment = new Gem300Engine(gem, ownsGemEngine: false);
        _ = equipment.ApplyModel(doc);
        Gem300ModelFactory.EnsureSoakHooks(gem);

        transport.Server.SessionSelected += (_, _) => telemetry.IncrementReconnect();
        transport.Server.PrimaryMessageReceived += (_, _) => telemetry.AddRx();
        transport.Server.ProtocolError += (_, _) => telemetry.IncrementError();

        await equipment.StartAsync(ct);
        Console.WriteLine($"[gem300-equipment] Listening on {options.Host}:{transport.Server.Port} (db={resolvedSpoolDb})");

        uint seq = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    seq++;
                    var dvid = new Dictionary<GemId, SecsItem> { [Gem300ModelFactory.SoakSeqDvid] = SecsItem.U4(seq) };
                    _ = await gem.TriggerEventAsync(Gem300ModelFactory.SoakStepCeid, dvid, ct);
                    telemetry.AddTx();
                    GemSpoolStats stats = await spoolStore.GetStatsAsync(ct);
                    telemetry.SetActiveSpoolCount(stats.Count);
                    await Task.Delay(250, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    telemetry.IncrementError();
                    await Console.Error.WriteLineAsync($"[gem300-equipment] Error: {ex.Message}");
                    await Task.Delay(250, ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }
}
