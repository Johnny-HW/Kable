namespace Kable.Gem.Spooling;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.States;
using Microsoft.Extensions.Logging;

/// <summary>
/// Coordinates exclusive spool purge/transmit execution and background S6F23 draining.
/// </summary>
[SuppressMessage(
    "IDisposableAnalyzers.Correctness",
    "IDISP006:Implement IDisposable",
    Justification = "GemSpoolTransmitter implements IAsyncDisposable and releases managed CTS asynchronously.")]
internal sealed partial class GemSpoolTransmitter : IAsyncDisposable
{
    private const int DefaultPeekBatchSize = 64;

    private readonly IGemSpoolStore _store;
    private readonly GemStateMachine _stateMachine;
    private readonly ILogger? _logger;
    private readonly Action<Exception>? _onTransmitError;
    private readonly object _transmitSync = new();
    private readonly CancellationTokenSource _shutdownCts = new();
    private CancellationTokenSource? _activeTransmitCts;
    private Task _activeTransmitTask = Task.CompletedTask;
    private int _transferBusy;
    private bool _disposed;

    public GemSpoolTransmitter(
        IGemSpoolStore store,
        GemStateMachine stateMachine,
        ILogger? logger,
        Action<Exception>? onTransmitError)
    {
        _store = store;
        _stateMachine = stateMachine;
        _logger = logger;
        _onTransmitError = onTransmitError;
    }

    public Task ActiveTransmitTask
    {
        get
        {
            lock (_transmitSync)
            {
                return _activeTransmitTask;
            }
        }
    }

    public bool TryAcquireBusy() => Interlocked.CompareExchange(ref _transferBusy, 1, 0) == 0;

    public void ReleaseBusy() => Interlocked.Exchange(ref _transferBusy, 0);

    public void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

    public Task WaitForIdleAsync(CancellationToken ct = default)
        => ActiveTransmitTask.WaitAsync(ct);

    public void CancelActive()
    {
        lock (_transmitSync)
        {
            _activeTransmitCts?.Cancel();
        }
    }

    public void StartBackground(
        Func<GemSpoolRecord, CancellationToken, Task<bool>> sender,
        uint maxTransmit)
    {
        lock (_transmitSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeTransmitTask = RunBackgroundAsync(sender, maxTransmit);
        }
    }

    public async Task<int> TransmitCoreAsync(
        Func<GemSpoolRecord, CancellationToken, Task<bool>> sender,
        uint maxTransmit,
        CancellationToken ct)
    {
        int transmitted = 0;
        try
        {
            GemSpoolStats initial = await _store.GetStatsAsync(ct).ConfigureAwait(false);
            if (initial.Count == 0)
            {
                _stateMachine.SetSpoolState(GemSpoolState.Inactive, "SpoolEmpty");
                return 0;
            }

            _stateMachine.SetSpoolState(GemSpoolState.Transmit, "TransmitSpool");
            while (maxTransmit == 0 || transmitted < maxTransmit)
            {
                int batchLimit = maxTransmit == 0
                    ? DefaultPeekBatchSize
                    : (int)Math.Min((uint)DefaultPeekBatchSize, maxTransmit - (uint)transmitted);

                IReadOnlyList<GemSpoolRecord> batch = await _store.PeekBatchAsync(batchLimit, ct).ConfigureAwait(false);
                if (batch.Count == 0)
                {
                    break;
                }

                long lastSentId = 0;
                bool stopped = false;
                for (int i = 0; i < batch.Count; i++)
                {
                    GemSpoolRecord record = batch[i];
                    if (!await sender(record, ct).ConfigureAwait(false))
                    {
                        stopped = true;
                        break;
                    }

                    lastSentId = record.SequenceId;
                    transmitted++;
                }

                if (lastSentId > 0)
                {
                    await _store.DeleteUpToAsync(lastSentId, ct).ConfigureAwait(false);
                }

                if (stopped)
                {
                    break;
                }
            }

            GemSpoolStats remaining = await _store.GetStatsAsync(ct).ConfigureAwait(false);
            _stateMachine.SetSpoolState(
                remaining.Count == 0 ? GemSpoolState.Inactive : GemSpoolState.Active,
                remaining.Count == 0 ? "SpoolTransmitted" : "SpoolTransmitPartial");
            return transmitted;
        }
        catch
        {
            if (_stateMachine.SpoolState == GemSpoolState.Transmit)
            {
                _stateMachine.SetSpoolState(GemSpoolState.Active, "SpoolTransmitInterrupted");
            }

            throw;
        }
    }

    public async Task PurgeCoreAsync(CancellationToken ct)
    {
        _stateMachine.SetSpoolState(GemSpoolState.Purge, "PurgeSpool");
        await _store.PurgeAsync(ct).ConfigureAwait(false);
        _stateMachine.SetSpoolState(GemSpoolState.Inactive, "SpoolPurged");
    }

    public async ValueTask DisposeAsync()
    {
        Task activeTask;
        CancellationTokenSource? activeCts;
        lock (_transmitSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            activeCts = _activeTransmitCts;
            activeTask = _activeTransmitTask;
        }

        await _shutdownCts.CancelAsync().ConfigureAwait(false);
        if (activeCts is not null)
        {
            try
            {
                await activeCts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        await activeTask.ConfigureAwait(false);
        _shutdownCts.Dispose();
    }

    private async Task RunBackgroundAsync(
        Func<GemSpoolRecord, CancellationToken, Task<bool>> sender,
        uint maxTransmit)
    {
        CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
        _activeTransmitCts?.Dispose();
        _activeTransmitCts = cts;
        try
        {
            _ = await Task.Run(() => TransmitCoreAsync(sender, maxTransmit, cts.Token), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _onTransmitError?.Invoke(ex);
            if (_logger is not null)
            {
                LogBackgroundTransmitFailed(_logger, ex);
            }
        }
        finally
        {
            ReleaseBusy();
            lock (_transmitSync)
            {
                if (ReferenceEquals(_activeTransmitCts, cts))
                {
                    _activeTransmitCts.Dispose();
                    _activeTransmitCts = null;
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Background GEM spool transmit failed unexpectedly.")]
    private static partial void LogBackgroundTransmitFailed(ILogger logger, Exception ex);
}
