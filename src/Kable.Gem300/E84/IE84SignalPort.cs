namespace Kable.Gem300.E84;

using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Hardware or simulated Parallel I/O (PIO) signal port for SEMI E84 AMHS/OHT handoffs.
/// </summary>
public interface IE84SignalPort
{
    E84ActiveSignals ActiveSignals { get; }
    E84PassiveSignals PassiveSignals { get; }

    event EventHandler<E84ActiveSignalsChangedEventArgs>? ActiveSignalsChanged;
    event EventHandler<E84PassiveSignalsChangedEventArgs>? PassiveSignalsChanged;

    void SetPassiveSignals(E84PassiveSignals signals);
}

/// <summary>
/// Thread-safe in-memory <see cref="IE84SignalPort"/> for deterministic OHT/AMHS handshake simulation and testing.
/// </summary>
public sealed class InMemoryE84SignalPort : IE84SignalPort
{
    private readonly object _sync = new();
    private E84ActiveSignals _activeSignals;
    private E84PassiveSignals _passiveSignals;

    public InMemoryE84SignalPort(
        E84ActiveSignals initialActive = E84ActiveSignals.None,
        E84PassiveSignals initialPassive = E84PassiveSignals.Es)
    {
        _activeSignals = initialActive;
        _passiveSignals = initialPassive;
    }

    public E84ActiveSignals ActiveSignals
    {
        get { lock (_sync) return _activeSignals; }
    }

    public E84PassiveSignals PassiveSignals
    {
        get { lock (_sync) return _passiveSignals; }
    }

    public event EventHandler<E84ActiveSignalsChangedEventArgs>? ActiveSignalsChanged;
    public event EventHandler<E84PassiveSignalsChangedEventArgs>? PassiveSignalsChanged;

    public void SetActiveSignals(E84ActiveSignals signals) => SetActiveSignalsCore(signals);

    public Task SetActiveSignalsAsync(E84ActiveSignals signals, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SetActiveSignalsCore(signals);
        return Task.CompletedTask;
    }

    private void SetActiveSignalsCore(E84ActiveSignals signals)
    {
        E84ActiveSignals prev;
        lock (_sync)
        {
            if (_activeSignals == signals)
            {
                return;
            }

            prev = _activeSignals;
            _activeSignals = signals;
        }

        ActiveSignalsChanged?.Invoke(this, new E84ActiveSignalsChangedEventArgs(prev, signals));
    }

    public void SetActiveBit(E84ActiveSignals bit, bool high)
    {
        E84ActiveSignals prev;
        E84ActiveSignals next;
        lock (_sync)
        {
            prev = _activeSignals;
            next = high ? (prev | bit) : (prev & ~bit);
            if (prev == next)
            {
                return;
            }

            _activeSignals = next;
        }

        ActiveSignalsChanged?.Invoke(this, new E84ActiveSignalsChangedEventArgs(prev, next));
    }

    public void SetPassiveSignals(E84PassiveSignals signals)
    {
        E84PassiveSignals prev;
        lock (_sync)
        {
            if (_passiveSignals == signals)
            {
                return;
            }

            prev = _passiveSignals;
            _passiveSignals = signals;
        }

        PassiveSignalsChanged?.Invoke(this, new E84PassiveSignalsChangedEventArgs(prev, signals));
    }
}
