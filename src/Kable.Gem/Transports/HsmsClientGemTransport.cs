namespace Kable.Gem.Transports;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// Adapts <see cref="IHsmsClient"/> (active HSMS-SS initiator) to <see cref="IGemTransport"/> for GEM equipment nodes.
/// </summary>
public sealed class HsmsClientGemTransport : IGemTransport
{
    private readonly IHsmsClient _client;
    private readonly bool _ownsClient;
    private int _isSelected;
    private int _disposed;

    public IHsmsClient Client => _client;
    public bool IsSelected => _client.IsSelected;
    public ushort DeviceId => _client.SessionId;

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    public event EventHandler<bool>? SelectedChanged;

    public HsmsClientGemTransport(HsmsOptions options, ILogger<HsmsClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _client = new HsmsClient(options, logger);
        _ownsClient = true;
        _isSelected = _client.IsSelected ? 1 : 0;
        _client.PrimaryMessageReceived += OnClientPrimaryMessageReceived;
    }

    public HsmsClientGemTransport(IHsmsClient client, bool ownsClient = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _ownsClient = ownsClient;
        _isSelected = client.IsSelected ? 1 : 0;
        _client.PrimaryMessageReceived += OnClientPrimaryMessageReceived;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _client.ConnectAsync(ct).ConfigureAwait(false);
        SyncSelectedState();
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _client.DisconnectAsync(ct).ConfigureAwait(false);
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
            return await _client.SendPrimaryAsync(stream, function, body, replyExpected, ct).ConfigureAwait(false);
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
            await _client.ReplyAsync(primary, body, ct).ConfigureAwait(false);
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
        if ((s9Function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(s9Function), "SECS-II S9Fx function must be odd and non-zero.");
        }

        try
        {
            if (_client is HsmsClient concrete)
            {
                await concrete.SendS9ErrorAsync(s9Function, offending.Header, ct).ConfigureAwait(false);
                return;
            }

            byte[] headerBytes = new byte[HsmsHeader.HeaderSize];
            offending.Header.WriteTo(headerBytes);
            await _client.SendPrimaryAsync(9, s9Function, SecsItem.B(headerBytes), replyExpected: false, ct).ConfigureAwait(false);
        }
        finally
        {
            SyncSelectedState();
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Disposes client only when owned by this adapter.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _client.PrimaryMessageReceived -= OnClientPrimaryMessageReceived;
        if (Interlocked.Exchange(ref _isSelected, 0) == 1)
        {
            SelectedChanged?.Invoke(this, false);
        }

        if (_ownsClient)
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnClientPrimaryMessageReceived(object? sender, HsmsMessage message)
        => PrimaryMessageReceived?.Invoke(this, message);

    private void SyncSelectedState()
    {
        int current = _client.IsSelected ? 1 : 0;
        int previous = Interlocked.Exchange(ref _isSelected, current);
        if (previous != current)
        {
            SelectedChanged?.Invoke(this, current != 0);
        }
    }
}
