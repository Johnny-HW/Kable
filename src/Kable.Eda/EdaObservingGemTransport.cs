namespace Kable.Eda;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Transparent <see cref="IGemTransport"/> decorator observing outbound S6F11 events and S5F1 alarms for EDA bridging.
/// </summary>
[SuppressMessage(
    "IDisposableAnalyzers.Correctness",
    "IDISP006:Implement IDisposable",
    Justification = "Implements IAsyncDisposable and forwards disposal only when owning the inner transport.")]
internal sealed class EdaObservingGemTransport : IGemTransport
{
    private readonly IGemTransport _inner;
    private readonly EdaOutboundNotifier _notifier;
    private readonly bool _ownsInner;

    public EdaObservingGemTransport(IGemTransport inner, EdaOutboundNotifier notifier, bool ownsInner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _ownsInner = ownsInner;
    }

    public bool IsSelected => _inner.IsSelected;
    public ushort DeviceId => _inner.DeviceId;

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived
    {
        add => _inner.PrimaryMessageReceived += value;
        remove => _inner.PrimaryMessageReceived -= value;
    }

    public event EventHandler<bool>? SelectedChanged
    {
        add => _inner.SelectedChanged += value;
        remove => _inner.SelectedChanged -= value;
    }

    public Task StartAsync(CancellationToken ct = default) => _inner.StartAsync(ct);

    public Task StopAsync(CancellationToken ct = default) => _inner.StopAsync(ct);

    public async Task<HsmsMessage?> SendPrimaryAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        HsmsMessage? reply = await _inner.SendPrimaryAsync(stream, function, body, replyExpected, ct).ConfigureAwait(false);
        if ((stream == 6 && function == 11) || (stream == 5 && function == 1))
        {
            await _notifier.NotifyAsync(stream, function, body, ct).ConfigureAwait(false);
        }

        return reply;
    }

    public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
        => _inner.ReplyAsync(primary, body, ct);

    public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default)
        => _inner.SendS9ErrorAsync(offending, s9Function, ct);

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Disposes inner transport only when ownership was transferred by the DI decorator factory.")]
    public ValueTask DisposeAsync()
        => _ownsInner ? _inner.DisposeAsync() : ValueTask.CompletedTask;
}
