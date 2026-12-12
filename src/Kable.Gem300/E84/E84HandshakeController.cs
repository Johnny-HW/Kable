namespace Kable.Gem300.E84;

using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Thread-safe SEMI E84 AMHS/OHT PIO handshake controller orchestrating <see cref="IE84SignalPort"/>,
/// TP1..TP6 watchdog timers, ES=0 / light-curtain aborts, and <see cref="ResetAsync"/> recovery.
/// </summary>
public sealed class E84HandshakeController : IAsyncDisposable
{
    private readonly IE84SignalPort _port;
    private readonly E84Options _options;
    private readonly TimeProvider _timeProvider;
    private readonly E84PioStateMachine _machine = new();
    private readonly object _sync = new();

    private bool _isWritingPassive;
    private int _disposed;
    private long _timerGeneration;
    private ITimer? _timer;

    public E84HandshakeController(IE84SignalPort port, E84Options? options = null, bool initialCarrierPresent = false)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _options = options ?? new E84Options();
        _timeProvider = _options.TimeProvider ?? TimeProvider.System;
        _machine.IsCarrierPresent = initialCarrierPresent;

        _port.ActiveSignalsChanged += OnActiveSignalsChanged;
        _port.PassiveSignalsChanged += OnPassiveSignalsChanged;
    }

    public E84HandshakeState State { get { lock (_sync) return _machine.State; } }
    public E84TransferType ActiveTransferType { get { lock (_sync) return _machine.TransferType; } }
    public E84FaultCode FaultCode { get { lock (_sync) return _machine.FaultCode; } }
    public string? FaultReason { get { lock (_sync) return _machine.FaultReason; } }
    public bool IsCarrierPresent { get { lock (_sync) return _machine.IsCarrierPresent; } }
    public bool IsTransferAvailable { get { lock (_sync) return _machine.IsTransferAvailable; } }
    public bool IsSafetyInterlockSafe { get { lock (_sync) return _machine.IsSafetySafe; } }

    public event EventHandler<E84StateChangedEventArgs>? StateChanged;
    public event EventHandler<E84FaultEventArgs>? Faulted;
    public event EventHandler<E84TransferCompletedEventArgs>? TransferCompleted;

    public Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        E84PassiveSignals signals;
        lock (_sync)
        {
            signals = _machine.ComputePassiveSignals();
        }

        WritePassiveSignals(signals);
        return Task.CompletedTask;
    }

    public Task SetAvailableAsync(bool available, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        UpdateAvailable(available);
        return Task.CompletedTask;
    }

    public Task SetCarrierPresentAsync(bool present, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        UpdateCarrierPresent(present);
        return Task.CompletedTask;
    }

    public Task TriggerEmergencyStopAsync(string? reason = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        string effectiveReason = string.IsNullOrWhiteSpace(reason)
            ? "Emergency Stop / Light-Curtain triggered (ES=0)."
            : reason;
        ExecuteStep(() => _machine.TriggerEmergencyStop(effectiveReason));
        return Task.CompletedTask;
    }

    public Task ResetAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        E84StateChangedEventArgs? change;
        E84PassiveSignals signals;
        lock (_sync)
        {
            _timerGeneration++;
            _timer?.Dispose();
            _timer = null;
            change = _machine.Reset();
            signals = _machine.ComputePassiveSignals();
        }

        WritePassiveSignals(signals);
        if (change is not null)
        {
            StateChanged?.Invoke(this, change);
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        _port.ActiveSignalsChanged -= OnActiveSignalsChanged;
        _port.PassiveSignalsChanged -= OnPassiveSignalsChanged;

        lock (_sync)
        {
            _timerGeneration++;
            _timer?.Dispose();
            _timer = null;
        }

        return ValueTask.CompletedTask;
    }

    internal void UpdateAvailable(bool available)
    {
        E84PassiveSignals? toWrite = null;
        lock (_sync)
        {
            _machine.IsTransferAvailable = available;
            if (_machine.State is E84HandshakeState.Idle or E84HandshakeState.WaitNextTransfer)
            {
                toWrite = _machine.ComputePassiveSignals();
            }
        }

        if (toWrite.HasValue)
        {
            WritePassiveSignals(toWrite.Value);
        }
    }

    internal void UpdateCarrierPresent(bool present)
        => ExecuteStep(() => _machine.HandleCarrierPresenceChanged(present, _options));

    private void OnPassiveSignalsChanged(object? sender, E84PassiveSignalsChangedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0 || _isWritingPassive || e.Current.HasFlag(E84PassiveSignals.Es))
        {
            return;
        }

        ExecuteStep(() => _machine.State == E84HandshakeState.Faulted && !_machine.IsSafetySafe
            ? default
            : _machine.TriggerEmergencyStop("External ES=0 safety interlock drop observed."));
    }

    private void OnActiveSignalsChanged(object? sender, E84ActiveSignalsChangedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        E84ActiveSignals active = e.Current;
        ExecuteStep(() => _machine.EvaluateActiveSignals(active, _options));
    }

    private void OnTimerElapsed(long generation, E84FaultCode timeoutCode)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        ExecuteStep(() => generation != _timerGeneration
            ? default
            : _machine.HandleTimerExpired(timeoutCode, _options));
    }

    private void ExecuteStep(Func<E84PioStepResult> evaluate)
    {
        E84PioStepResult step;
        E84PassiveSignals? toWrite = null;
        lock (_sync)
        {
            step = evaluate();
            if (step.Changed)
            {
                _timerGeneration++;
                _timer?.Dispose();
                _timer = step.DueTime.HasValue
                    ? _timeProvider.CreateTimer(
                        static state =>
                        {
                            var cookie = (E84TimerCookie)state!;
                            cookie.Controller.OnTimerElapsed(cookie.Generation, cookie.TimeoutCode);
                        },
                        new E84TimerCookie(this, _timerGeneration, step.TimeoutCode),
                        step.DueTime.Value,
                        Timeout.InfiniteTimeSpan)
                    : null;

                if (step.UpdatePassive)
                {
                    toWrite = _machine.ComputePassiveSignals();
                }
            }
        }

        if (toWrite.HasValue)
        {
            WritePassiveSignals(toWrite.Value);
        }

        DispatchEvents(step);
    }

    private void WritePassiveSignals(E84PassiveSignals signals)
    {
        _isWritingPassive = true;
        try
        {
            _port.SetPassiveSignals(signals);
        }
        finally
        {
            _isWritingPassive = false;
        }
    }

    private void DispatchEvents(E84PioStepResult step)
    {
        if (step.StateChange is not null)
        {
            StateChanged?.Invoke(this, step.StateChange);
        }

        if (step.Completed is not null)
        {
            TransferCompleted?.Invoke(this, step.Completed);
        }

        if (step.Fault is not null)
        {
            Faulted?.Invoke(this, step.Fault);
        }
    }

    private sealed class E84TimerCookie(E84HandshakeController controller, long generation, E84FaultCode timeoutCode)
    {
        public E84HandshakeController Controller { get; } = controller;
        public long Generation { get; } = generation;
        public E84FaultCode TimeoutCode { get; } = timeoutCode;
    }
}
