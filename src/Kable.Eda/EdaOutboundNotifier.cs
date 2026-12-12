namespace Kable.Eda;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Hsms.Secs2;

/// <summary>
/// Decoupled internal pub/sub relay notifying <see cref="EdaGemBridge"/> of outbound GEM primary messages
/// without creating a circular DI dependency between <c>IGemTransport</c> and <c>IGemEngine</c>.
/// </summary>
internal sealed class EdaOutboundNotifier
{
    public event Func<byte, byte, SecsItem?, CancellationToken, Task>? OutboundPrimarySent;

    public Task NotifyAsync(byte stream, byte function, SecsItem? body, CancellationToken ct)
    {
        Func<byte, byte, SecsItem?, CancellationToken, Task>? handler = OutboundPrimarySent;
        return handler is null ? Task.CompletedTask : handler(stream, function, body, ct);
    }
}
