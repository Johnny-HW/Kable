"""Verifies concurrent StartAsync failure propagation under thread-pool starvation."""

from __future__ import annotations

import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import uuid
import xml.sax.saxutils

PROBE_PROGRAM_CS = """using Kable.Codecs;
using Kable.Core;
using Kable.Engine;

ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
ThreadPool.GetMaxThreads(out int maxWorkers, out int maxIo);
if (!ThreadPool.SetMinThreads(1, 1) || !ThreadPool.SetMaxThreads(1, 1))
    throw new Exception("Unable to control diagnostic thread pool.");
using var workerEntered = new ManualResetEventSlim();
using var workerRelease = new ManualResetEventSlim();
ThreadPool.QueueUserWorkItem(_ => { workerEntered.Set(); workerRelease.Wait(); });
if (!workerEntered.Wait(TimeSpan.FromSeconds(10))) throw new Exception("Worker did not start.");
var factory = new FailureFactory();
var session = new KableSession<string>(factory, new AsciiLineCodec());
using var caller = new CancellationTokenSource();
using var starterDone = new ManualResetEventSlim();
Exception? starterError = null;
var starterThread = new Thread(() =>
{
    try { session.StartAsync().AsTask().GetAwaiter().GetResult(); }
    catch (Exception error) { starterError = error; }
    finally { starterDone.Set(); }
}) { IsBackground = true };
starterThread.Start();
Task? firstWaiter = null;
try
{
    if (!factory.Entered.Wait(TimeSpan.FromSeconds(10))) throw new Exception("Factory did not start.");
    firstWaiter = session.StartAsync(caller.Token).AsTask();
    factory.Release.Set();
    if (!starterDone.Wait(TimeSpan.FromSeconds(10))) throw new Exception("Starter did not finish.");
}
finally
{
    workerRelease.Set();
    factory.Release.Set();
    ThreadPool.SetMaxThreads(maxWorkers, maxIo);
    ThreadPool.SetMinThreads(minWorkers, minIo);
}
if (!ReferenceEquals(starterError, factory.Failure)) throw new Exception("Starter lost original failure.");
if (caller.IsCancellationRequested) throw new Exception("Uncanceled caller was unexpectedly canceled.");
var waiterError = FailureOf(firstWaiter!);
if (!ReferenceEquals(waiterError, factory.Failure))
    throw new Exception($"Uncanceled waiter received {waiterError.GetType().Name} instead of original connection failure.");
if (factory.Calls != 1 || session.IsConnected || session.State != SessionLifecycleState.Stopped)
    throw new Exception("Connection count or terminal state was incorrect.");
if (!ReferenceEquals(FailureOf(session.DisposeAsync().AsTask()), factory.Failure))
    throw new Exception("Cleanup lost original connection failure.");
if (!starterThread.Join(TimeSpan.FromSeconds(10))) throw new Exception("Starter thread did not exit.");
Console.WriteLine("PASS: starter, uncanceled waiter and cleanup preserve the same connection failure.");

static Exception FailureOf(Task task)
{
    try { task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(); }
    catch (Exception error) { return error; }
    throw new Exception("Expected operation to fail.");
}

sealed class FailureFactory : IConnectionFactory
{
    public ManualResetEventSlim Entered { get; } = new();
    public ManualResetEventSlim Release { get; } = new();
    public Exception Failure { get; } = new InvalidOperationException("Original connection failure");
    public int Calls { get; private set; }
    public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        Calls++;
        Entered.Set();
        if (!Release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Factory gate timed out.");
        throw Failure;
    }
}
"""


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--configuration",
        "-c",
        default="Release",
        help="Build configuration (default: Release).",
    )
    parser.add_argument(
        "--keep-artifacts",
        action="store_true",
        help="Keep temporary probe project directory after passing.",
    )
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    repo_root = Path(__file__).resolve().parents[5]
    kable_csproj = repo_root / "src" / "Kable" / "Kable.csproj"
    if not kable_csproj.is_file():
        print(f"Expected project file not found: {kable_csproj}", file=sys.stderr)
        return 1

    probe_root = Path(tempfile.gettempdir()) / f"kable-start-race-{uuid.uuid4().hex}"
    probe_root.mkdir(parents=True, exist_ok=True)

    runtime_project = xml.sax.saxutils.escape(str(kable_csproj), {'"': "&quot;", "'": "&apos;"})
    probe_csproj = probe_root / "Probe.csproj"
    probe_csproj.write_text(
        "<Project Sdk=\"Microsoft.NET.Sdk\">\n"
        "  <PropertyGroup>\n"
        "    <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>\n"
        "    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>\n"
        "  </PropertyGroup>\n"
        f"  <ItemGroup><ProjectReference Include=\"{runtime_project}\" /></ItemGroup>\n"
        "</Project>\n",
        encoding="utf-8",
    )
    (probe_root / "Program.cs").write_text(PROBE_PROGRAM_CS, encoding="utf-8")

    build_result = subprocess.run(
        ["dotnet", "build", str(probe_csproj), "-c", args.configuration, "--verbosity", "quiet"],
        check=False,
    )
    if build_result.returncode != 0:
        print(f"Failed to build startup regression probe. Artifacts: {probe_root}", file=sys.stderr)
        return build_result.returncode

    probe_dll = probe_root / "bin" / args.configuration / "net10.0" / "Probe.dll"
    for attempt in range(1, 4):
        run_result = subprocess.run(["dotnet", str(probe_dll)], check=False)
        if run_result.returncode != 0:
            print(
                f"Startup regression probe failed on execution {attempt}. Artifacts: {probe_root}",
                file=sys.stderr,
            )
            return run_result.returncode

    if args.keep_artifacts:
        print(f"Concurrent-start regression passed three controlled executions. Artifacts: {probe_root}")
    else:
        shutil.rmtree(probe_root, ignore_errors=True)
        print("Concurrent-start regression passed three controlled executions.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
