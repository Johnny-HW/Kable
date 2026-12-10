namespace Kable.SoakRunner;

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (!SoakOptions.TryParse(args, out SoakOptions? options, out string? error, out bool showHelp) || options is null)
        {
            if (showHelp)
            {
                Console.WriteLine(SoakOptions.GetUsage());
                return 0;
            }

            await Console.Error.WriteLineAsync(error ?? "Invalid arguments.");
            await Console.Error.WriteLineAsync(SoakOptions.GetUsage());
            return 2;
        }

        string? tempDir = null;
        string? resolvedSpoolDb = options.SpoolDbPath;
        if (options.Mode is SoakMode.Gem300Loopback or SoakMode.Gem300Equipment &&
            string.IsNullOrWhiteSpace(resolvedSpoolDb))
        {
            tempDir = Path.Combine(Path.GetTempPath(), "kable-soak-runner", Guid.NewGuid().ToString("N"));
            resolvedSpoolDb = Path.Combine(tempDir, "soak_spool.db");
        }

        using var telemetry = new SoakTelemetry(resolvedSpoolDb);
        using var userCancelCts = new CancellationTokenSource();
        using var durationCts = CancellationTokenSource.CreateLinkedTokenSource(userCancelCts.Token);
        durationCts.CancelAfter(options.Duration);

        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            _ = userCancelCts.CancelAsync();
        };
        Console.CancelKeyPress += onCancel;

        var sw = Stopwatch.StartNew();
        using var reportStopCts = CancellationTokenSource.CreateLinkedTokenSource(durationCts.Token);
        try
        {
            Task workTask = options.Mode switch
            {
                SoakMode.Gem300Loopback => Gem300LoopbackRunner.RunAsync(
                    options, resolvedSpoolDb!, telemetry, durationCts.Token),
                SoakMode.Gem300Equipment => Gem300EquipmentRunner.RunAsync(
                    options, resolvedSpoolDb!, telemetry, durationCts.Token),
                SoakMode.Gem300Host => Gem300HostRunner.RunAsync(options, telemetry, durationCts.Token),
                SoakMode.ModbusTcp => ModbusTcpSoakRunner.RunAsync(options, telemetry, durationCts.Token),
                _ => throw new InvalidOperationException($"Unsupported mode {options.Mode}.")
            };

            Task reportTask = RunTelemetryReporterAsync(
                sw,
                TimeSpan.FromSeconds(options.ReportIntervalSeconds),
                telemetry,
                reportStopCts.Token);

            try
            {
                await workTask;
            }
            finally
            {
                await reportStopCts.CancelAsync();
                await reportTask;
            }
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }

        sw.Stop();
        telemetry.PrintReport(sw.Elapsed);

        if (tempDir is not null && Directory.Exists(tempDir))
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        bool passed = telemetry.ErrorCount == 0 && (telemetry.TxCount > 0 || options.Mode == SoakMode.Gem300Equipment);
        return passed ? 0 : 1;
    }

    private static async Task RunTelemetryReporterAsync(
        Stopwatch sw,
        TimeSpan interval,
        SoakTelemetry telemetry,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(interval, ct);
                telemetry.PrintReport(sw.Elapsed);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }
}
