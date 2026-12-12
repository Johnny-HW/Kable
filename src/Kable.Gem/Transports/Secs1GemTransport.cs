namespace Kable.Gem.Transports;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Gem.Abstractions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs1;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// Adapts <see cref="Secs1Session"/> (SEMI E4 SECS-I) to <see cref="IGemTransport"/> for GEM equipment or host nodes.
/// </summary>
public sealed class Secs1GemTransport : IGemTransport
{
    private readonly Secs1Session _session;
    private readonly bool _ownsSession;
    private int _isSelected;
    private int _disposed;

    public Secs1Session Session => _session;
    public bool IsSelected => Volatile.Read(ref _disposed) == 0 && _session.IsRunning;
    public ushort DeviceId => _session.DeviceId;

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    public event EventHandler<bool>? SelectedChanged;

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of Secs1Session is transferred to this adapter and disposed in DisposeAsync().")]
    public Secs1GemTransport(
        IConnectionContext connection,
        Secs1Options options,
        ILogger<Secs1Session>? logger = null)
        : this(new Secs1Session(connection, options, logger), ownsSession: true)
    {
    }

    public Secs1GemTransport(Secs1Session session, bool ownsSession = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _ownsSession = ownsSession;
        _isSelected = session.IsRunning ? 1 : 0;
        _session.PrimaryMessageReceived += OnSessionPrimaryMessageReceived;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _session.StartAsync(ct).ConfigureAwait(false);
        SyncSelectedState();
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _session.StopAsync(ct).ConfigureAwait(false);
        SyncSelectedState();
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
            return await _session.SendPrimaryAsync(stream, function, body, replyExpected, ct).ConfigureAwait(false);
        }
        finally
        {
            SyncSelectedState();
        }
    }

    public async Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        try
        {
            await _session.ReplyAsync(primary, body, ct).ConfigureAwait(false);
        }
        finally
        {
            SyncSelectedState();
        }
    }

    public async Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(offending);

        try
        {
            await _session.SendS9ErrorAsync(s9Function, offending.Header, ct).ConfigureAwait(false);
        }
        finally
        {
            SyncSelectedState();
        }
    }

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Disposes session only when owned by this adapter.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _session.PrimaryMessageReceived -= OnSessionPrimaryMessageReceived;
        if (Interlocked.Exchange(ref _isSelected, 0) == 1)
        {
            SelectedChanged?.Invoke(this, false);
        }

        if (_ownsSession)
        {
            await _session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnSessionPrimaryMessageReceived(object? sender, HsmsMessage message)
        => PrimaryMessageReceived?.Invoke(this, message);

    private void SyncSelectedState()
    {
        int current = Volatile.Read(ref _disposed) == 0 && _session.IsRunning ? 1 : 0;
        int previous = Interlocked.Exchange(ref _isSelected, current);
        if (previous != current)
        {
            SelectedChanged?.Invoke(this, current != 0);
        }
    }
}
