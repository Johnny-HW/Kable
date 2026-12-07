using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FluentModbus;
using Kable.Engine;
using Kable.Modbus;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Kable.Transports;

namespace Kable.Comparison.Modbus;

public sealed record ModbusMeasurement(
    string Library, int Round, int Registers, int Connections, int Operations,
    double ConnectBatchMs, double MeanUs, double P50Us, double P95Us, double P99Us,
    double RequestsPerSecond, double AllocatedBytesPerOperation, double CpuMs, int Gen0, int Gen1, int Gen2);

public static class ModbusComparisonRunner
{
    private static readonly string[] Libraries = ["KableModbus", "FluentModbus"];
    private static readonly int[] RegisterCounts = [1, 16, 100];
    private static readonly int[] ConnectionCounts = [1, 16];

    public static async Task RunAsync(string[] args)
    {
        if (args.Contains("--help", StringComparer.Ordinal))
        {
            Console.WriteLine("Modbus TCP comparison: --modbus --iterations 5000 --warmup 200 --rounds 3 --output <directory>");
            return;
        }
        string Get(string key, string fallback)
        {
            int index = Array.IndexOf(args, key);
            return index < 0 ? fallback : index + 1 < args.Length ? args[index + 1]
                : throw new ArgumentException($"Missing value for {key}");
        }
        int iterations = int.Parse(Get("--iterations", "5000"), CultureInfo.InvariantCulture);
        int warmup = int.Parse(Get("--warmup", "200"), CultureInfo.InvariantCulture);
        int rounds = int.Parse(Get("--rounds", "3"), CultureInfo.InvariantCulture);
        if (iterations < 1 || warmup < 0 || rounds < 1) throw new ArgumentOutOfRangeException(nameof(args));

        string output = Path.GetFullPath(Get("--output", "artifacts/modbus-comparison"));
        Directory.CreateDirectory(output);
        string worker = Get("--worker", "");
        if (worker.Length > 0)
        {
            int round = int.Parse(Get("--round", "1"), CultureInfo.InvariantCulture);
            var rows = new List<ModbusMeasurement>();
            foreach (int registers in RegisterCounts)
            foreach (int connections in ConnectionCounts)
            {
                Console.WriteLine($"{worker}: {registers} registers / {connections} connections");
                rows.Add(await MeasureAsync(worker, round, registers, connections, iterations, warmup));
            }
            await File.WriteAllTextAsync(Path.Combine(output, Get("--file", "worker.json")),
                JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
            return;
        }

        var all = new List<ModbusMeasurement>();
        var random = new Random(20261030);
        for (int round = 1; round <= rounds; round++)
        foreach (string name in Libraries.OrderBy(_ => random.Next()))
        {
            string file = $"{name}-{round}.json";
            var info = new ProcessStartInfo("dotnet") { UseShellExecute = false };
            foreach (string value in new[] { Assembly.GetExecutingAssembly().Location, "--modbus",
                "--worker", name, "--round", round.ToString(CultureInfo.InvariantCulture),
                "--iterations", iterations.ToString(CultureInfo.InvariantCulture),
                "--warmup", warmup.ToString(CultureInfo.InvariantCulture), "--output", output, "--file", file })
                info.ArgumentList.Add(value);
            using var process = Process.Start(info) ?? throw new IOException("Cannot start worker");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException($"{name} failed: {process.ExitCode}");
            all.AddRange(JsonSerializer.Deserialize<List<ModbusMeasurement>>(
                await File.ReadAllTextAsync(Path.Combine(output, file)))!);
        }

        await WriteResultsAsync(output, all, iterations, warmup, rounds);
        Console.WriteLine($"Results: {Path.Combine(output, "modbus-results.md")}");
    }

    private static async Task<ModbusMeasurement> MeasureAsync(
        string library, int round, int registers, int connections, int iterations, int warmup)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        await using var server = new MockModbusTcpServer();
        var clients = new List<IModbusBenchClient>(connections);
        var connect = Stopwatch.StartNew();
        try
        {
            for (int i = 0; i < connections; i++)
            {
                IModbusBenchClient client = library switch
                {
                    "KableModbus" => new KableModbusBenchClient(),
                    "FluentModbus" => new FluentModbusBenchClient(),
                    _ => throw new ArgumentException($"Unknown Modbus library: {library}", nameof(library))
                };
                clients.Add(client);
                await client.ConnectAsync(server.Port, ct);
            }
            connect.Stop();

            await Task.WhenAll(clients.Select(async c =>
            {
                for (int i = 0; i < warmup; i++) await c.ReadAndValidateAsync((ushort)registers, ct);
            }));

            int perClient = Math.Max(1, (iterations + connections - 1) / connections);
            var samples = clients.Select(_ => new double[perClient]).ToArray();
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            long allocated = GC.GetTotalAllocatedBytes(true);
            var clock = Stopwatch.StartNew();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var workers = clients.Select((c, idx) => WorkAsync(c, samples[idx], gate.Task)).ToArray();
            gate.SetResult();
            await Task.WhenAll(workers);
            clock.Stop();

            long allocationDelta = GC.GetTotalAllocatedBytes(true) - allocated;
            double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            int d0 = GC.CollectionCount(0) - g0, d1 = GC.CollectionCount(1) - g1, d2 = GC.CollectionCount(2) - g2;
            var sorted = samples.SelectMany(s => s).Order().ToArray();
            double Percentile(double p) => sorted[Math.Max(0, (int)Math.Ceiling(sorted.Length * p) - 1)];

            return new ModbusMeasurement(
                library, round, registers, connections, sorted.Length, connect.Elapsed.TotalMilliseconds,
                sorted.Average(), Percentile(0.5), Percentile(0.95), Percentile(0.99),
                sorted.Length / clock.Elapsed.TotalSeconds, (double)allocationDelta / sorted.Length,
                cpuMs, d0, d1, d2);

            async Task WorkAsync(IModbusBenchClient client, double[] target, Task startGate)
            {
                await startGate;
                for (int i = 0; i < target.Length; i++)
                {
                    long before = Stopwatch.GetTimestamp();
                    await client.ReadAndValidateAsync((ushort)registers, ct);
                    target[i] = Stopwatch.GetElapsedTime(before).TotalMicroseconds;
                }
            }
        }
        finally
        {
            var cleanup = await Task.WhenAll(clients.Select(async c =>
            {
                try { await c.DisposeAsync(); return (Exception?)null; }
                catch (Exception ex) { return ex; }
            }));
            var failures = cleanup.OfType<Exception>().ToArray();
            if (failures.Length > 0) throw new AggregateException(failures);
        }
    }

    private static async Task WriteResultsAsync(
        string output, List<ModbusMeasurement> rows, int iterations, int warmup, int rounds)
    {
        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
        await File.WriteAllTextAsync(Path.Combine(output, "modbus-results.json"), JsonSerializer.Serialize(rows, jsonOpts));
        var properties = typeof(ModbusMeasurement).GetProperties();
        var csv = new StringBuilder(string.Join(",", properties.Select(p => p.Name)) + "\n");
        foreach (var row in rows)
            csv.AppendLine(string.Join(",", properties.Select(p => Convert.ToString(p.GetValue(row), CultureInfo.InvariantCulture))));
        await File.WriteAllTextAsync(Path.Combine(output, "modbus-results.csv"), csv.ToString());

        var versions = new Dictionary<string, string>();
        foreach (string asmName in new[] { "Kable", "Kable.Modbus", "FluentModbus" })
        {
            var loaded = Assembly.Load(asmName);
            versions[asmName] = loaded.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? loaded.GetName().Version!.ToString();
        }
        var environment = new { Utc = DateTimeOffset.UtcNow, OS = RuntimeInformation.OSDescription,
            Runtime = RuntimeInformation.FrameworkDescription, Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            CpuIdentifier = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            LogicalProcessors = Environment.ProcessorCount, ServerGC = System.Runtime.GCSettings.IsServerGC,
            Iterations = iterations, WarmupPerConnection = warmup, Rounds = rounds, Versions = versions };
        await File.WriteAllTextAsync(Path.Combine(output, "environment.json"), JsonSerializer.Serialize(environment, jsonOpts));

        var md = new StringBuilder("# Modbus TCP comparison\n\n");
        md.AppendLine("Loopback FC03 Read Holding Registers; one outstanding request per connection. Setup excluded. Each cell is the median of separate process rounds.\n");
        md.AppendLine("| Library | Registers | Connections | p50 µs | p95 µs | p99 µs | requests/s | B/op | CPU ms |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        static double Median(IEnumerable<double> values) { var a = values.Order().ToArray(); return (a[(a.Length - 1) / 2] + a[a.Length / 2]) / 2; }
        foreach (var g in rows.GroupBy(r => (r.Library, r.Registers, r.Connections))
            .OrderBy(g => g.Key.Registers).ThenBy(g => g.Key.Connections).ThenBy(g => g.Key.Library))
            md.AppendLine(FormattableString.Invariant(
                $"| {g.Key.Library} | {g.Key.Registers} | {g.Key.Connections} | {Median(g.Select(r => r.P50Us)):F2} | {Median(g.Select(r => r.P95Us)):F2} | {Median(g.Select(r => r.P99Us)):F2} | {Median(g.Select(r => r.RequestsPerSecond)):F0} | {Median(g.Select(r => r.AllocatedBytesPerOperation)):F0} | {Median(g.Select(r => r.CpuMs)):F1} |"));
        await File.WriteAllTextAsync(Path.Combine(output, "modbus-results.md"), md.ToString());
    }

    private static void ValidateRegisters(ReadOnlySpan<ushort> actual, ushort expectedCount)
    {
        if (actual.Length != expectedCount)
            throw new InvalidDataException($"Expected {expectedCount} registers, got {actual.Length}.");
        for (int i = 0; i < expectedCount; i++)
        {
            ushort expected = MockModbusTcpServer.ExpectedRegister(0, i);
            if (actual[i] != expected)
                throw new InvalidDataException($"Register[{i}] mismatch: expected {expected}, got {actual[i]}.");
        }
    }

    private interface IModbusBenchClient : IAsyncDisposable
    {
        Task ConnectAsync(int port, CancellationToken ct);
        Task ReadAndValidateAsync(ushort count, CancellationToken ct);
    }

    private sealed class KableModbusBenchClient : IModbusBenchClient
    {
        private ModbusTcpMaster? _master;
        public async Task ConnectAsync(int port, CancellationToken ct)
        {
            var session = new KableSession<ModbusTcpMessage>(new TcpConnectionFactory("127.0.0.1", port), new ModbusTcpCodec());
            _master = new ModbusTcpMaster(session, new ModbusTcpOptions { Host = "127.0.0.1", Port = port, DefaultUnitId = 1, Timeout = TimeSpan.FromSeconds(10) });
            await _master.StartAsync(ct);
        }
        public async Task ReadAndValidateAsync(ushort count, CancellationToken ct) =>
            ValidateRegisters(await _master!.ReadHoldingRegistersAsync(0, count, unitId: 1, ct), count);
        public ValueTask DisposeAsync() => _master is not null ? _master.DisposeAsync() : ValueTask.CompletedTask;
    }

    private sealed class FluentModbusBenchClient : IModbusBenchClient
    {
        private readonly FluentModbus.ModbusTcpClient _client = new();
        public Task ConnectAsync(int port, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            _client.Connect(new IPEndPoint(IPAddress.Loopback, port), ModbusEndianness.BigEndian);
            return Task.CompletedTask;
        }
        public async Task ReadAndValidateAsync(ushort count, CancellationToken ct) =>
            ValidateRegisters((await _client.ReadHoldingRegistersAsync<ushort>(1, 0, count, ct)).Span, count);
        public ValueTask DisposeAsync() { _client.Dispose(); return ValueTask.CompletedTask; }
    }
}
