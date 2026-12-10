namespace Kable.Gem.Transports;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Gem.Abstractions;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// Adapts <see cref="HsmsServer"/> (passive HSMS-SS listener) to <see cref="IGemTransport"/> for GEM equipment nodes.
/// </summary>
public sealed class HsmsServerGemTransport : IGemTransport
{
    private readonly HsmsServer _server;
    private readonly bool _ownsServer;
    private int _isSelected;
    private int _disposed;

    public HsmsServer Server => _server;
    public bool IsSelected => _server.HasSelectedSession;
    public ushort DeviceId { get; }

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    public event EventHandler<bool>? SelectedChanged;

    public HsmsServerGemTransport(HsmsOptions options, ILogger<HsmsServer>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _server = new HsmsServer(options, logger);
        DeviceId = options.SessionId;
        _ownsServer = true;
        _isSelected = _server.HasSelectedSession ? 1 : 0;

        _server.PrimaryMessageReceived += OnServerPrimaryMessageReceived;
        _server.SessionSelected += OnServerSessionSelected;
        _server.SessionDisconnected += OnServerSessionDisconnected;
    }

    public HsmsServerGemTransport(HsmsServer server, ushort deviceId = 0, bool ownsServer = false)
    {
        ArgumentNullException.ThrowIfNull(server);
        _server = server;
        DeviceId = deviceId;
        _ownsServer = ownsServer;
        _isSelected = server.HasSelectedSession ? 1 : 0;

        _server.PrimaryMessageReceived += OnServerPrimaryMessageReceived;
        _server.SessionSelected += OnServerSessionSelected;
        _server.SessionDisconnected += OnServerSessionDisconnected;
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _server.StartAsync(ct);
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _server.StopAsync(ct: ct).ConfigureAwait(false);
        if (!_server.HasSelectedSession && Interlocked.Exchange(ref _isSelected, 0) == 1)
        {
            SelectedChanged?.Invoke(this, false);
        }
    }

    public Task<HsmsMessage?> SendPrimaryAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _server.SendPrimaryAsync(stream, function, body, replyExpected, ct);
    }

    public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _server.ReplyAsync(primary, body, ct);
    }

    public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _server.SendS9ErrorAsync(offending, s9Function, ct);
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Disposes server only when owned by this adapter.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _server.PrimaryMessageReceived -= OnServerPrimaryMessageReceived;
        _server.SessionSelected -= OnServerSessionSelected;
        _server.SessionDisconnected -= OnServerSessionDisconnected;

        if (_ownsServer)
        {
            await _server.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnServerPrimaryMessageReceived(object? sender, HsmsServerMessageEventArgs args)
        => PrimaryMessageReceived?.Invoke(this, args.Message);

    private void OnServerSessionSelected(object? sender, ServerSessionEventArgs<HsmsMessage> args)
    {
        if (Interlocked.Exchange(ref _isSelected, 1) == 0)
        {
            SelectedChanged?.Invoke(this, true);
        }
    }

    private void OnServerSessionDisconnected(object? sender, ServerSessionEventArgs<HsmsMessage> args)
    {
        if (!_server.HasSelectedSession && Interlocked.Exchange(ref _isSelected, 0) == 1)
        {
            SelectedChanged?.Invoke(this, false);
        }
    }
}
