namespace Kable.SoakRunner;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Host;
using Kable.Gem.Modeling;
using Kable.Gem.Spooling;
using Kable.Gem.Transports;
using Kable.Gem300;
using Kable.Gem300.Host;
using Kable.Hsms;

internal static class Gem300LoopbackRunner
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
        gemOptions.EstablishCommDelay = TimeSpan.FromMilliseconds(50);

        var serverHsms = new HsmsOptions
        {
            Host = options.Host,
            Port = options.Port,
            SessionId = deviceId,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5)
        };

        await using var transport = new HsmsServerGemTransport(serverHsms);
        await using var spoolStore = new SqliteGemSpoolStore(gemOptions);
        await using var gem = new GemEngine(transport, gemOptions, spoolStore, ownsTransport: false);
        var g300Opts = new Gem300Options();
        g300Opts.E87.BypassCarrierIdVerification = true;
        g300Opts.E87.BypassSlotMapVerification = true;
        g300Opts.E87.AutoProceedOnIdVerified = false;
        g300Opts.E40.MaxQueueCapacity = 256;
        g300Opts.E94.MaxQueueCapacity = 256;

        await using var equipment = new Gem300Engine(gem, g300Opts, ownsGemEngine: false);
        _ = equipment.ApplyModel(doc);
        Gem300ModelFactory.EnsureSoakHooks(gem);
        await equipment.StartAsync(ct);

        uint lotIndex = 0;
        await using Gem300HostSimulator host = CreateHostSimulator(options.Host, transport.Server.Port, deviceId, telemetry);
        try
        {
            await ConnectAndConfigureHostAsync(equipment, host, telemetry, ct);

            while (!ct.IsCancellationRequested)
            {
                lotIndex++;
                bool injectSpoolCycle = lotIndex % 10 == 0;
                try
                {
                    await Gem300LotWorkload.RunSingleLotAsync(equipment, host, lotIndex, injectSpoolCycle, spoolStore, telemetry, ct);
                    if (injectSpoolCycle)
                    {
                        await host.ConnectAsync(ct);
                        await WaitUntilCommunicatingAsync(equipment.Gem, ct);
                        telemetry.IncrementReconnect();
                        byte rsda = await host.Gem.PurgeOrTransmitSpoolAsync(0, ct);
                        await gem.Spooling.WaitForTransmitIdleAsync(ct);
                        _ = await host.E40.DequeueProcessJobsAsync(lotIndex, [$"PJ-{lotIndex:D6}"], ct);
                        telemetry.AddTx(2);
                        telemetry.AddRx();
                        if (rsda is not 0 and not 2)
                        {
                            telemetry.IncrementError();
                        }
                    }

                    GemSpoolStats stats = await spoolStore.GetStatsAsync(ct);
                    telemetry.SetActiveSpoolCount(stats.Count);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    telemetry.IncrementError();
                    await Console.Error.WriteLineAsync($"[gem300-loopback] Lot {lotIndex} error: {ex.Message}");
                    await Task.Delay(100, ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private static Gem300HostSimulator CreateHostSimulator(string hostIp, int port, ushort deviceId, SoakTelemetry telemetry)
    {
        var host = new Gem300HostSimulator(new HsmsOptions
        {
            Host = hostIp,
            Port = port,
            SessionId = deviceId,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T5ConnectSeparation = TimeSpan.Zero,
            T6ControlTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
            LinktestInterval = TimeSpan.FromSeconds(2)
        });

        host.Gem.EventReportReceived += (_, _) => telemetry.AddRx();
        host.Gem.AlarmReportReceived += (_, _) => telemetry.AddRx();
        return host;
    }

    private static async Task ConnectAndConfigureHostAsync(
        Gem300Engine equipment,
        Gem300HostSimulator host,
        SoakTelemetry telemetry,
        CancellationToken ct)
    {
        await host.ConnectAsync(ct);
        await WaitUntilCommunicatingAsync(equipment.Gem, ct);
        if (!equipment.Gem.State.IsOnline)
        {
            _ = await host.Gem.RequestOfflineAsync(ct);
            _ = await host.Gem.RequestOnlineAsync(ct);
            telemetry.AddTx(2);
            telemetry.AddRx(2);
        }

        GemSpoolConfigResult cfg = await host.Gem.ConfigureSpoolingAsync([(6, [11]), (5, [1])], ct);
        telemetry.AddTx();
        telemetry.AddRx();
        if (!cfg.Accepted)
        {
            telemetry.IncrementError();
        }
    }

    private static async Task WaitUntilCommunicatingAsync(IGemEngine gem, CancellationToken ct)
    {
        while (!gem.State.IsCommunicating && !ct.IsCancellationRequested)
        {
            await Task.Delay(10, ct);
        }
    }
}
