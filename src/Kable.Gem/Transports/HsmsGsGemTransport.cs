namespace Kable.Gem.Transports;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Abstractions;
using Kable.Hsms;
using Kable.Hsms.HsmsGs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Adapts <see cref="HsmsGsSessionHandle"/> (SEMI E37.2 HSMS-GS logical session) to <see cref="IGemTransport"/>.
/// </summary>
public sealed class HsmsGsGemTransport : IGemTransport
{
    private readonly HsmsGsSessionHandle _handle;
    private readonly HsmsGsMultiplexer? _multiplexer;
    private readonly HsmsGsRole _role;
    private readonly bool _ownsHandle;
    private readonly bool _ownsMultiplexer;
    private int _isSelected;
    private int _disposed;

    public HsmsGsSessionHandle Handle => _handle;
    public HsmsGsRole Role => _role;
    public bool IsSelected => Volatile.Read(ref _disposed) == 0 && _handle.IsSelected;
    public ushort DeviceId => _handle.SessionId;

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    public event EventHandler<bool>? SelectedChanged;

    public HsmsGsGemTransport(
        HsmsGsSessionHandle handle,
        HsmsGsRole role = HsmsGsRole.Active,
        bool ownsHandle = false)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _handle = handle;
        _role = role;
        _ownsHandle = ownsHandle;
        _isSelected = handle.IsSelected ? 1 : 0;

        _handle.PrimaryMessageReceived += OnHandlePrimaryMessageReceived;
        _handle.SelectedChanged += OnHandleSelectedChanged;
    }

    public HsmsGsGemTransport(
        HsmsGsMultiplexer multiplexer,
        ushort sessionId,
        bool ownsMultiplexer = false)
        : this(
            (multiplexer ?? throw new ArgumentNullException(nameof(multiplexer))).GetOrAddSession(sessionId),
            multiplexer.Role,
            ownsHandle: ownsMultiplexer)
    {
        _multiplexer = multiplexer;
        _ownsMultiplexer = ownsMultiplexer;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        if (_multiplexer is not null && !_multiplexer.IsRunning)
        {
            await _multiplexer.StartAsync(ct).ConfigureAwait(false);
        }

        if (_role == HsmsGsRole.Active && !_handle.IsSelected)
        {
            await _handle.SelectAsync(ct).ConfigureAwait(false);
        }

        SyncSelectedState(_handle.IsSelected);
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        if (_handle.IsSelected)
        {
            try
            {
                await _handle.DeselectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DeviceDisconnectedException or HsmsException)
            {
                // Multiplexer or transport closed concurrently during shutdown.
            }
        }

        if (_ownsMultiplexer && _multiplexer is not null)
        {
            await _multiplexer.StopAsync(ct).ConfigureAwait(false);
        }

        SyncSelectedState(_handle.IsSelected);
    }

    public async Task<HsmsMessage?> SendPrimaryAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        try
        {
            return await _handle.SendPrimaryAsync(stream, function, body, replyExpected, ct).ConfigureAwait(false);
        }
        finally
        {
            SyncSelectedState(_handle.IsSelected);
        }
    }

    public async Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        try
        {
            await _handle.ReplyAsync(primary, body, ct).ConfigureAwait(false);
        }
        finally
        {
            SyncSelectedState(_handle.IsSelected);
        }
    }

    public async Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(offending);

        try
        {
            await _handle.SendS9ErrorAsync(s9Function, offending.Header, ct).ConfigureAwait(false);
        }
        finally
        {
            SyncSelectedState(_handle.IsSelected);
        }
    }

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Disposes multiplexer only when owned by this adapter.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _handle.PrimaryMessageReceived -= OnHandlePrimaryMessageReceived;
        _handle.SelectedChanged -= OnHandleSelectedChanged;

        if (_ownsMultiplexer && _multiplexer is not null)
        {
            await _multiplexer.DisposeAsync().ConfigureAwait(false);
        }
        else if (_ownsHandle && _handle.IsSelected)
        {
            try
            {
                await _handle.DeselectAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DeviceDisconnectedException or HsmsException or OperationCanceledException or ObjectDisposedException)
            {
                // Multiplexer already closed or deselected during teardown.
            }
        }

        if (Interlocked.Exchange(ref _isSelected, 0) == 1)
        {
            SelectedChanged?.Invoke(this, false);
        }
    }

    private void OnHandlePrimaryMessageReceived(object? sender, HsmsMessage message)
        => PrimaryMessageReceived?.Invoke(this, message);

    private void OnHandleSelectedChanged(object? sender, bool isSelected)
        => SyncSelectedState(isSelected);

    private void SyncSelectedState(bool isSelected)
    {
        int current = Volatile.Read(ref _disposed) == 0 && isSelected ? 1 : 0;
        int previous = Interlocked.Exchange(ref _isSelected, current);
        if (previous != current)
        {
            SelectedChanged?.Invoke(this, current != 0);
        }
    }
}
