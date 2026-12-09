namespace Kable.Transport.Ipc;

using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

public sealed class IpcNamedPipeClientFactory : IConnectionFactory
{
    private readonly string _pipeName;
    private readonly string _serverName;
    private readonly int _timeoutMs;
    private readonly bool _currentUserOnly;

    public IpcNamedPipeClientFactory(string pipeName, string serverName = ".", int timeoutMs = 5000)
        : this(pipeName, serverName, timeoutMs, currentUserOnly: true)
    {
    }

    public IpcNamedPipeClientFactory(string pipeName, string serverName, int timeoutMs, bool currentUserOnly)
    {
        _pipeName = pipeName;
        _serverName = serverName;
        _timeoutMs = timeoutMs;
        _currentUserOnly = currentUserOnly;
    }

    public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        var pipeOptions = PipeOptions.Asynchronous;
#if NET8_0_OR_GREATER
        if (_currentUserOnly)
        {
            pipeOptions |= PipeOptions.CurrentUserOnly;
        }
#endif
        var pipeStream = new NamedPipeClientStream(
            _serverName,
            _pipeName,
            PipeDirection.InOut,
            pipeOptions);

        try
        {
#if NETSTANDARD2_0
            using (ct.Register(() => { try { pipeStream.Dispose(); } catch (ObjectDisposedException) { } }))
            {
                await Task.Run(() => pipeStream.Connect(_timeoutMs), ct).ConfigureAwait(false);
            }
#else
            await pipeStream.ConnectAsync(_timeoutMs, ct).ConfigureAwait(false);
#endif
            return new IpcNamedPipeConnectionContext(pipeStream, _pipeName);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[IpcNamedPipeClientFactory] ConnectAsync failed: {ex.Message}");
#if !NETSTANDARD2_0
            await pipeStream.DisposeAsync().ConfigureAwait(false);
#else
            pipeStream.Dispose();
#endif
            throw;
        }
    }
}
