namespace Kable.SoakRunner;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Host;
using Kable.Gem300.Host;
using Kable.Hsms;

internal static class Gem300HostRunner
{
    public static async Task RunAsync(SoakOptions options, SoakTelemetry telemetry, CancellationToken ct)
    {
        var hsmsOptions = new HsmsOptions
        {
            Host = options.Host,
            Port = options.Port,
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(10),
            T5ConnectSeparation = TimeSpan.FromMilliseconds(200),
            T6ControlTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
            LinktestInterval = TimeSpan.FromSeconds(5)
        };

        await using var host = new Gem300HostSimulator(hsmsOptions);
        host.Gem.EventReportReceived += (_, _) => telemetry.AddRx();
        host.Gem.AlarmReportReceived += (_, _) => telemetry.AddRx();
        if (host.Client is HsmsClient hsmsClient)
        {
            hsmsClient.ProtocolError += (_, _) => telemetry.IncrementError();
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!host.IsSelected)
                {
                    await host.ConnectAsync(ct);
                    telemetry.IncrementReconnect();

                    GemEstablishCommResult comm = await host.Gem.EstablishCommAsync(ct);
                    telemetry.AddTx();
                    telemetry.AddRx();
                    if (!comm.Accepted)
                    {
                        telemetry.IncrementError();
                    }

                    _ = await host.Gem.RequestOnlineAsync(ct);
                    _ = await host.Gem.ConfigureSpoolingAsync([(6, [11]), (5, [1])], ct);
                    _ = await host.Gem.PurgeOrTransmitSpoolAsync(0, ct);
                    telemetry.AddTx(3);
                    telemetry.AddRx(3);
                }

                await host.LinktestAsync(ct);
                _ = await host.Gem.AreYouThereAsync(ct);
                _ = await host.E39.GetObjectTypesAsync(ct: ct);
                _ = await host.E40.GetRemainingSpaceAsync(ct);
                telemetry.AddTx(4);
                telemetry.AddRx(4);

                await Task.Delay(250, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                telemetry.IncrementError();
                await Console.Error.WriteLineAsync($"[gem300-host] Error: {ex.Message}");
                try { await Task.Delay(500, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            }
        }
    }
}
