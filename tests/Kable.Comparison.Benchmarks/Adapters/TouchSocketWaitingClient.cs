using System.Text;
using TouchSocket.Core;
using TouchSocket.Sockets;

namespace Kable.Comparison.Adapters;

public sealed class TouchSocketWaitingClient : IComparisonClient
{
    private readonly TouchSocket.Sockets.TcpClient _client = new();
    private IWaitingClient<ITcpClient, IReceiverResult>? _waitingClient;

    public async Task ConnectAsync(int port, CancellationToken ct)
    {
        await _client.SetupAsync(new TouchSocketConfig()
            .SetRemoteIPHost($"tcp://127.0.0.1:{port}")
            .SetNoDelay(true)
            .SetSingleStreamDataHandlingAdapter(() => new TerminatorPackageAdapter("\n")));
        await _client.ConnectAsync(ct);
        _waitingClient = _client.CreateWaitingClient(new WaitingOptions());
    }

    public async Task<string> QueryAsync(string request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        byte[] payload = Encoding.ASCII.GetBytes(request);
        using var response = await _waitingClient!.SendThenResponseAsync(payload, ct);
        return Encoding.ASCII.GetString(response.Memory.Span).TrimEnd('\r', '\n');
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_waitingClient is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync();
            }
            else if (_waitingClient is IDisposable disposable)
            {
                disposable.Dispose();
            }

            if (_client.Online)
            {
                await _client.CloseAsync("Comparison cleanup", CancellationToken.None);
            }
        }
        finally
        {
            _client.Dispose();
        }
    }
}
