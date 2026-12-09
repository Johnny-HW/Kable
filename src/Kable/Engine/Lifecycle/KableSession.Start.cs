namespace Kable.Engine;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Observability;

public enum SessionLifecycleState
{
    Created = 0,
    Starting = 1,
    Running = 2,
    Stopping = 3,
    Stopped = 4,
    Disposed = 5
}

public sealed partial class KableSession<TMessage>
{
    public SessionLifecycleState State => _lifecycle.State;

    public async ValueTask StartAsync(CancellationToken ct = default)
    {
        if (_sessionOptions.AlarmOverflowMode == AlarmOverflowMode.SpoolToStorage && _sessionOptions.OnAlarmOverflowAsync == null)
        {
            throw new InvalidOperationException(
                "KableSession configuration error: AlarmOverflowMode is set to SpoolToStorage, but OnAlarmOverflowAsync callback is not provided.");
        }

        using var linkedCts = _lifecycle.CreateLinkedSessionCts(ct);
        var outcome = await _lifecycle.TryEnterStartAsync(
            () => _healthTracker.SetState(DeviceConnectionState.Connecting), ct).ConfigureAwait(false);

        if (outcome == Lifecycle.StartGateOutcome.AlreadyRunning) return;
        if (outcome == Lifecycle.StartGateOutcome.WaitForStarter)
        {
            await _lifecycle.WaitForStarterAsync(WaitWithCancellationAsync, ct, linkedCts.Token).ConfigureAwait(false);
            return;
        }

        // ConnectAsync is executed outside the lifecycle lock so it does not block concurrent StopAsync.
        IConnectionContext context;
        try
        {
            context = await _connectionFactory.ConnectAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _lifecycle.PublishStartFailure(ex);
            await PerformCleanupAsync(ex).ConfigureAwait(false);
            throw;
        }

        bool committed = await _lifecycle.TryCommitRunningAsync(
            () =>
            {
                _context = context;
                _context.ConnectionClosed.Register(OnConnectionClosed);
                Volatile.Write(ref _lastInboundTicks, _timeProvider.GetTimestamp());
            },
            () => StartBackgroundLoops(context)).ConfigureAwait(false);

        if (!committed)
        {
            await DisposeOrphanContextAsync(context).ConfigureAwait(false);
            var cancelEx = new OperationCanceledException("Session was stopped or disposed while establishing connection.");
            _lifecycle.PublishStartFailure(cancelEx);
            throw cancelEx;
        }
    }

    private void StartBackgroundLoops(IConnectionContext context)
    {
        bool isSimulated = context.EndpointDescription?.Contains("InMemory", StringComparison.OrdinalIgnoreCase) == true
            || context.EndpointDescription?.Contains("Mock", StringComparison.OrdinalIgnoreCase) == true
            || context.EndpointDescription?.Contains("Simulat", StringComparison.OrdinalIgnoreCase) == true;
        _healthTracker.SetState(isSimulated ? DeviceConnectionState.Simulated : DeviceConnectionState.Connected);

        var sessionToken = _lifecycle.SessionToken;
        _outboundPumpTask = Task.Run(OutboundPumpLoopAsync, CancellationToken.None);
        _deliveryTask = _delivery.RunAsync(sessionToken);
        _readLoopTask = Task.Run(ReadLoopAsync, CancellationToken.None);
        _alarmSpool.Start(sessionToken);

        if (_heartbeatOptions != null)
        {
            _heartbeatTask = Task.Run(HeartbeatLoopAsync, CancellationToken.None);
        }
    }

    private static async ValueTask DisposeOrphanContextAsync(IConnectionContext context)
    {
        try
        {
            await context.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception disposeEx) when (disposeEx is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"[KableSession] Orphan context dispose failed: {disposeEx.Message}");
        }
    }
}
