namespace Kable.Engine;

using System.Collections.Generic;
using System.Threading;

public sealed partial class KableSession<TMessage>
{
    public IAsyncEnumerable<TMessage> Stream => GetStreamAsync(CancellationToken.None);

    public IAsyncEnumerable<TMessage> GetStreamAsync(CancellationToken ct = default)
        => _streamMultiplexer.GetStreamAsync(ct);

    public IAsyncEnumerable<TMessage> GetAlarmsAsync(CancellationToken ct = default)
        => _streamMultiplexer.GetAlarmsAsync(ct);
}
