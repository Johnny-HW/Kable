namespace Kable.Transport.Ipc;

using System;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Core.Transports;

public sealed class IpcNamedPipeConnectionContext : IConnectionContext
{
    private readonly Stream _pipeStream;
    private readonly System.IO.Pipes.NamedPipeClientStream? _ownedClientPipe;
    private readonly StreamConnectionLifetime _lifetime;

    public string ConnectionId { get; }
    public string EndpointDescription { get; }
    public PipeReader Input { get; }
    public PipeWriter Output { get; }
    public CancellationToken ConnectionClosed => _lifetime.Closed;

    public IpcNamedPipeConnectionContext(Stream pipeStream, string pipeName)
    {
        _pipeStream = pipeStream;
        ConnectionId = Guid.NewGuid().ToString("N");
        EndpointDescription = $"ipc://local/{pipeName}";

        Input = PipeReader.Create(pipeStream, new StreamPipeReaderOptions(leaveOpen: true));
        Output = PipeWriter.Create(pipeStream, new StreamPipeWriterOptions(leaveOpen: true));
        _lifetime = new StreamConnectionLifetime(_pipeStream, Input, Output, _pipeStream.Close);
    }

    internal IpcNamedPipeConnectionContext(string serverName, string pipeName, System.IO.Pipes.PipeOptions pipeOptions)
    {
        _ownedClientPipe = new System.IO.Pipes.NamedPipeClientStream(serverName, pipeName, System.IO.Pipes.PipeDirection.InOut, pipeOptions);
        _pipeStream = _ownedClientPipe;
        ConnectionId = Guid.NewGuid().ToString("N");
        EndpointDescription = $"ipc://local/{pipeName}";

        Input = PipeReader.Create(_ownedClientPipe, new StreamPipeReaderOptions(leaveOpen: true));
        Output = PipeWriter.Create(_ownedClientPipe, new StreamPipeWriterOptions(leaveOpen: true));
        _lifetime = new StreamConnectionLifetime(_ownedClientPipe, Input, Output, _ownedClientPipe.Close);
    }

    internal async Task ConnectClientAsync(int timeoutMs, CancellationToken ct)
    {
        if (_ownedClientPipe == null) throw new InvalidOperationException("Not a client-owned pipe context.");
        await _ownedClientPipe.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
    }

    public void Abort(string reason) => _lifetime.Abort();

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _lifetime.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (_ownedClientPipe != null)
            {
#if !NETSTANDARD2_0
                await _ownedClientPipe.DisposeAsync().ConfigureAwait(false);
#else
                _ownedClientPipe.Dispose();
#endif
            }
        }
    }
}
