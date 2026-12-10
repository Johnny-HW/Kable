namespace Kable.Gem.Abstractions;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Transport contract bridging SEMI E30 GEM services with an underlying HSMS session.
/// </summary>
public interface IGemTransport : IAsyncDisposable
{
    bool IsSelected { get; }
    ushort DeviceId { get; }

    event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    event EventHandler<bool>? SelectedChanged;

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);

    Task<HsmsMessage?> SendPrimaryAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default);

    Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default);
    Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default);
}
