namespace Kable.Hsms;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Asynchronous SEMI E37 HSMS-SS and SEMI E5 SECS-II client.
/// </summary>
public interface IHsmsClient : IAsyncDisposable
{
    bool IsConnected { get; }
    bool IsSelected { get; }
    ushort SessionId { get; }

    event EventHandler<HsmsMessage>? PrimaryMessageReceived;

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    Task<HsmsMessage?> SendPrimaryAsync(byte stream, byte function, SecsItem? body = null, bool replyExpected = true, CancellationToken ct = default);
    Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default);
    Task LinktestAsync(CancellationToken ct = default);
}
