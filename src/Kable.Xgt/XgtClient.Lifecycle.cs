namespace Kable.Xgt;

using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Xgt.Protocol;

public sealed partial class XgtClient
{
    public Task ConnectAsync(CancellationToken ct = default)
        => _lifecycle.ConnectAsync(ct: ct);

    public Task DisconnectAsync(CancellationToken ct = default)
        => _lifecycle.DisconnectAsync(ct: ct);

    public ValueTask DisposeAsync()
        => _lifecycle.DisposeAsync();

    private IDeviceSession<XgtFrame> RequireSession()
        => _lifecycle.RequireSession("XGT session is not connected. Call ConnectAsync() first.");

    private ushort NextInvokeId() => unchecked((ushort)Interlocked.Increment(ref _nextInvokeId));
}
