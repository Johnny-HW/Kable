namespace Kable.SoakRunner;

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

internal sealed class SoakTelemetry : IDisposable
{
    private readonly Process _currentProcess = Process.GetCurrentProcess();
    private readonly string? _walPath;
    private long _txCount;
    private long _rxCount;
    private long _reconnectCount;
    private long _activeSpoolCount;
    private long _errorCount;
    private int _disposed;

    public SoakTelemetry(string? spoolDbPath)
    {
        _walPath = string.IsNullOrWhiteSpace(spoolDbPath) ? null : spoolDbPath + "-wal";
    }

    public long TxCount => Volatile.Read(ref _txCount);
    public long RxCount => Volatile.Read(ref _rxCount);
    public long ReconnectCount => Volatile.Read(ref _reconnectCount);
    public long ActiveSpoolCount => Volatile.Read(ref _activeSpoolCount);
    public long ErrorCount => Volatile.Read(ref _errorCount);

    public void AddTx(long count = 1) => Interlocked.Add(ref _txCount, count);
    public void AddRx(long count = 1) => Interlocked.Add(ref _rxCount, count);
    public void IncrementReconnect() => Interlocked.Increment(ref _reconnectCount);
    public void IncrementError() => Interlocked.Increment(ref _errorCount);
    public void SetActiveSpoolCount(long count) => Volatile.Write(ref _activeSpoolCount, count);

    public string FormatReport(TimeSpan elapsed)
    {
        _currentProcess.Refresh();
        long walBytes = ReadWalBytes();
        long heapBytes = GC.GetTotalMemory(forceFullCollection: false);
        int handleCount = _currentProcess.HandleCount;

        return string.Format(
            CultureInfo.InvariantCulture,
            "[SOAK {0:hh\\:mm\\:ss\\.ff}] tx={1} rx={2} reconnects={3} spool={4} walBytes={5} heapBytes={6} handles={7} errors={8}",
            elapsed,
            TxCount,
            RxCount,
            ReconnectCount,
            ActiveSpoolCount,
            walBytes,
            heapBytes,
            handleCount,
            ErrorCount);
    }

    public void PrintReport(TimeSpan elapsed) => Console.WriteLine(FormatReport(elapsed));

    private long ReadWalBytes()
    {
        if (_walPath is null)
        {
            return 0;
        }

        try
        {
            var info = new FileInfo(_walPath);
            return info.Exists ? info.Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _currentProcess.Dispose();
        }
    }
}
