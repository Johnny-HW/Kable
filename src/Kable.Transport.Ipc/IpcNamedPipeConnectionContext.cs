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

    public void Abort(string reason) => _lifetime.Abort();
    public ValueTask DisposeAsync() => _lifetime.DisposeAsync();
}
