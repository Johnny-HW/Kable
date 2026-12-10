namespace Kable.Gem300.E90;

using System;

/// <summary>
/// Thread-safe SEMI E90 Substrate state machine tracking TransportState, ProcessingState, and IDStatus.
/// </summary>
public sealed class E90SubstrateStateMachine
{
    private readonly object _sync = new();
    private E90SubstrateTransportState _transportState = E90SubstrateTransportState.AtSource;
    private E90SubstrateProcessingState _processingState = E90SubstrateProcessingState.NeedsProcessing;
    private E90SubstrateIdStatus _idStatus = E90SubstrateIdStatus.NotRead;

    public E90SubstrateTransportState TransportState
    {
        get { lock (_sync) return _transportState; }
    }

    public E90SubstrateProcessingState ProcessingState
    {
        get { lock (_sync) return _processingState; }
    }

    public E90SubstrateIdStatus IdStatus
    {
        get { lock (_sync) return _idStatus; }
    }

    public event EventHandler<E90StateChangedEventArgs<E90SubstrateTransportState>>? TransportStateChanged;
    public event EventHandler<E90StateChangedEventArgs<E90SubstrateProcessingState>>? ProcessingStateChanged;
    public event EventHandler<E90StateChangedEventArgs<E90SubstrateIdStatus>>? IdStatusChanged;

    public bool TrySetTransportState(E90SubstrateTransportState target, string? reason = null)
    {
        E90StateChangedEventArgs<E90SubstrateTransportState>? change = null;
        lock (_sync)
        {
            if (_processingState == E90SubstrateProcessingState.Lost || _transportState == target)
            {
                return false;
            }

            E90SubstrateTransportState prev = _transportState;
            _transportState = target;
            change = new E90StateChangedEventArgs<E90SubstrateTransportState>(
                prev,
                target,
                reason ?? nameof(TrySetTransportState));
        }

        return Raise(TransportStateChanged, change);
    }

    public bool TryStartProcessing(string? reason = null)
        => TryTransitionProcessing(
            static current => current == E90SubstrateProcessingState.NeedsProcessing,
            E90SubstrateProcessingState.InProcess,
            reason ?? nameof(TryStartProcessing));

    public bool TryCompleteProcessing(
        E90SubstrateProcessingState outcome = E90SubstrateProcessingState.Processed,
        string? reason = null)
    {
        if (outcome is not (
            E90SubstrateProcessingState.Processed or
            E90SubstrateProcessingState.Aborted or
            E90SubstrateProcessingState.Stopped or
            E90SubstrateProcessingState.Rejected))
        {
            return false;
        }

        return TryTransitionProcessing(
            static current => current == E90SubstrateProcessingState.InProcess,
            outcome,
            reason ?? nameof(TryCompleteProcessing));
    }

    public bool TryAbortProcessing(string? reason = null)
        => TryCompleteProcessing(E90SubstrateProcessingState.Aborted, reason ?? nameof(TryAbortProcessing));

    public bool TryStopProcessing(string? reason = null)
        => TryCompleteProcessing(E90SubstrateProcessingState.Stopped, reason ?? nameof(TryStopProcessing));

    public bool TryReject(string? reason = null)
        => TryTransitionProcessing(
            static current => current is not (E90SubstrateProcessingState.Lost or E90SubstrateProcessingState.Rejected),
            E90SubstrateProcessingState.Rejected,
            reason ?? nameof(TryReject));

    public bool TryMarkLost(string? reason = null)
        => TryTransitionProcessing(
            static current => current != E90SubstrateProcessingState.Lost,
            E90SubstrateProcessingState.Lost,
            reason ?? nameof(TryMarkLost));

    public bool TrySkip(string? reason = null)
        => TryTransitionProcessing(
            static current => current == E90SubstrateProcessingState.NeedsProcessing,
            E90SubstrateProcessingState.Skipped,
            reason ?? nameof(TrySkip));

    public bool TryRecover(
        E90SubstrateProcessingState targetState = E90SubstrateProcessingState.NeedsProcessing,
        string? reason = null)
    {
        if (targetState is E90SubstrateProcessingState.InProcess or E90SubstrateProcessingState.Lost)
        {
            return false;
        }

        return TryTransitionProcessing(
            static current => current is
                E90SubstrateProcessingState.Aborted or
                E90SubstrateProcessingState.Stopped or
                E90SubstrateProcessingState.Rejected or
                E90SubstrateProcessingState.Lost or
                E90SubstrateProcessingState.Skipped,
            targetState,
            reason ?? nameof(TryRecover));
    }

    public bool TryBeginIdConfirmation(bool bypass, string? reason = null)
    {
        E90StateChangedEventArgs<E90SubstrateIdStatus>? change = null;
        lock (_sync)
        {
            if (_idStatus != E90SubstrateIdStatus.NotRead)
            {
                return false;
            }

            E90SubstrateIdStatus next = bypass
                ? E90SubstrateIdStatus.Confirmed
                : E90SubstrateIdStatus.WaitingForHost;
            _idStatus = next;
            change = new E90StateChangedEventArgs<E90SubstrateIdStatus>(
                E90SubstrateIdStatus.NotRead,
                next,
                reason ?? nameof(TryBeginIdConfirmation));
        }

        return Raise(IdStatusChanged, change);
    }

    public bool TryCompleteIdConfirmation(bool confirmed, string? reason = null)
    {
        E90StateChangedEventArgs<E90SubstrateIdStatus>? change = null;
        lock (_sync)
        {
            if (_idStatus != E90SubstrateIdStatus.WaitingForHost)
            {
                return false;
            }

            E90SubstrateIdStatus next = confirmed
                ? E90SubstrateIdStatus.Confirmed
                : E90SubstrateIdStatus.ConfirmationFailed;
            _idStatus = next;
            change = new E90StateChangedEventArgs<E90SubstrateIdStatus>(
                E90SubstrateIdStatus.WaitingForHost,
                next,
                reason ?? nameof(TryCompleteIdConfirmation));
        }

        return Raise(IdStatusChanged, change);
    }

    private bool TryTransitionProcessing(
        Func<E90SubstrateProcessingState, bool> guard,
        E90SubstrateProcessingState target,
        string reason)
    {
        E90StateChangedEventArgs<E90SubstrateProcessingState>? change = null;
        lock (_sync)
        {
            if (!guard(_processingState))
            {
                return false;
            }

            E90SubstrateProcessingState prev = _processingState;
            _processingState = target;
            change = new E90StateChangedEventArgs<E90SubstrateProcessingState>(prev, target, reason);
        }

        return Raise(ProcessingStateChanged, change);
    }

    private bool Raise<TState>(
        EventHandler<E90StateChangedEventArgs<TState>>? handler,
        E90StateChangedEventArgs<TState>? args)
        where TState : struct, Enum
    {
        if (args is null)
        {
            return false;
        }

        handler?.Invoke(this, args);
        return true;
    }
}
