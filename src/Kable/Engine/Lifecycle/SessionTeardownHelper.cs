namespace Kable.Engine.Lifecycle;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

internal enum StartGateOutcome
{
    AlreadyRunning = 0,
    WaitForStarter = 1,
    Starter = 2
}

/// <summary>
/// Bounded loop joining and exception-safe disposal helpers for session teardown.
/// </summary>
internal static class SessionTeardownHelper
{
    internal static async ValueTask JoinTasksBoundedAsync(IEnumerable<Task?> tasks, TimeSpan timeout)
    {
        var pending = new List<Task>();
        foreach (var task in tasks)
        {
            if (task != null) pending.Add(task);
        }
        if (pending.Count == 0) return;

        var joinAllTask = Task.WhenAll(pending);
        // Observe faults even when the bounded shutdown wait expires first.
        _ = joinAllTask.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        await Task.WhenAny(joinAllTask, Task.Delay(timeout, CancellationToken.None)).ConfigureAwait(false);
    }

    internal static void CancelCtsSync(CancellationTokenSource cts)
    {
        // Synchronous Cancel() is required here: CancelAsync() dispatches registered
        // callbacks on the ThreadPool and deadlocks under ThreadPool starvation
        // during concurrent StartAsync failure cleanup (verified by verify_concurrent_start.py).
#pragma warning disable CA1849, MA0045, MA0042, VSTHRD103
        try { cts.Cancel(); }
#pragma warning restore CA1849, MA0045, MA0042, VSTHRD103
        catch (ObjectDisposedException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[KableSession] Session CTS already disposed: {ex.Message}");
        }
    }

    internal static async ValueTask WaitForTaskCompletionAsync(Task task, TimeSpan timeout)
    {
        if (task.IsCompleted) return;
        try { await Task.WhenAny(task, Task.Delay(timeout, CancellationToken.None)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"[KableSession] Start wait during cleanup observed: {ex.Message}");
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Teardown helper intentionally disposes session-owned resources.")]
    internal static void DisposeQuietly(IDisposable disposable, string label)
    {
        try { disposable.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"[KableSession] {label} dispose failed: {ex.Message}");
        }
    }
}
