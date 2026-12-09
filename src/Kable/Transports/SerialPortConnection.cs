namespace Kable.Transports;

using System;
using System.IO.Pipelines;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Core.Transports;

public sealed class SerialPortConnectionContext : IConnectionContext
{
    private readonly SerialPort _port;
    private readonly StreamConnectionLifetime _lifetime;

    public string ConnectionId { get; }
    public string EndpointDescription { get; }
    public PipeReader Input { get; }
    public PipeWriter Output { get; }
    public CancellationToken ConnectionClosed => _lifetime.Closed;

    public SerialPortConnectionContext(SerialPort port)
        : this(port, port.BaseStream, false)
    {
    }

    internal SerialPortConnectionContext(SerialPort port, System.IO.Stream stream, bool ownsStream = true)
    {
        _port = port;
        ConnectionId = Guid.NewGuid().ToString("N");
        EndpointDescription = $"Serial {port.PortName} ({port.BaudRate},{port.DataBits},{port.Parity},{port.StopBits})";

        Input = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        Output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        _lifetime = new StreamConnectionLifetime(
            ownsStream ? stream : System.IO.Stream.Null,
            Input,
            Output,
            ClosePort);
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
            _port.Dispose();
        }
    }

    private void ClosePort()
    {
        try { _port.Close(); } catch (Exception) { /* Serial port already closed or physical cable unplugged */ }
    }
}
