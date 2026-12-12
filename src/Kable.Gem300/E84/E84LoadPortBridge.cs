namespace Kable.Gem300.E84;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem300.E87;

/// <summary>
/// Synchronizes a SEMI E84 <see cref="E84HandshakeController"/> with an E87 <see cref="E87LoadPortStateMachine"/>
/// (<c>ReadyToLoad</c>, <c>TransferBlocked</c>, <c>ReadyToUnload</c>, and <c>Auto</c>/<c>Manual</c> availability).
/// </summary>
public sealed class E84LoadPortBridge : IDisposable
{
    private readonly E84HandshakeController _controller;
    private readonly E87LoadPortStateMachine _loadPort;
    private int _disposed;

    public E84LoadPortBridge(E84HandshakeController controller, E87LoadPortStateMachine loadPort)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _loadPort = loadPort ?? throw new ArgumentNullException(nameof(loadPort));

        _loadPort.TransferStateChanged += OnLoadPortTransferStateChanged;
        _loadPort.AccessModeChanged += OnLoadPortAccessModeChanged;
        _controller.TransferCompleted += OnTransferCompleted;
    }

    public Task InitializeAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        SyncControllerFromLoadPort();
        return _controller.StartAsync(ct);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _loadPort.TransferStateChanged -= OnLoadPortTransferStateChanged;
        _loadPort.AccessModeChanged -= OnLoadPortAccessModeChanged;
        _controller.TransferCompleted -= OnTransferCompleted;
    }

    private void OnLoadPortTransferStateChanged(object? sender, E87StateChangedEventArgs<E87TransferState> e)
        => SyncControllerFromLoadPort();

    private void OnLoadPortAccessModeChanged(object? sender, E87StateChangedEventArgs<E87AccessMode> e)
        => SyncControllerFromLoadPort();

    private void OnTransferCompleted(object? sender, E84TransferCompletedEventArgs e)
    {
        if (e.TransferType == E84TransferType.Load)
        {
            _loadPort.TrySetTransferState(E87TransferState.TransferBlocked, "E84LoadCompleted");
        }
        else if (e.TransferType == E84TransferType.Unload)
        {
            if (_loadPort.AssociationState == E87AssociationState.Associated)
            {
                _loadPort.TryDisassociate("E84UnloadCompleted");
            }

            _loadPort.TrySetTransferState(E87TransferState.ReadyToLoad, "E84UnloadCompleted");
        }

        SyncControllerFromLoadPort();
    }

    private void SyncControllerFromLoadPort()
    {
        E87TransferState state = _loadPort.TransferState;
        bool isAuto = _loadPort.AccessMode == E87AccessMode.Auto;
        bool carrierPresent = state is E87TransferState.ReadyToUnload or E87TransferState.TransferBlocked;
        bool available = isAuto && state is E87TransferState.ReadyToLoad or E87TransferState.ReadyToUnload;

        _controller.UpdateCarrierPresent(carrierPresent);
        _controller.UpdateAvailable(available);
    }
}
