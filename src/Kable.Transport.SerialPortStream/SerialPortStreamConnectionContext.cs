namespace Kable.Transport.SerialPortStream;

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Core.Transports;
using Kable.Exceptions;
using RJCP.IO.Ports;
using RjcpSerialPortStream = RJCP.IO.Ports.SerialPortStream;

public sealed class SerialPortStreamConnectionContext : IConnectionContext
{
    private readonly RjcpSerialPortStream _port;
    private readonly string _portName;
    private readonly StreamConnectionLifetime _lifetime;
    private readonly bool _abortOnSerialError;
    private readonly Action<SerialError>? _onSerialError;
    private readonly Action? _onClosed;
    private int _closedNotified;

    public string ConnectionId { get; }
    public string EndpointDescription { get; }
    public PipeReader Input { get; }
    public PipeWriter Output { get; }
    public CancellationToken ConnectionClosed => _lifetime.Closed;

    public SerialPortStreamConnectionContext(RjcpSerialPortStream port, SerialPortStreamOptions? options = null)
        : this(port, port, ownsStream: false, options: options, onClosed: null)
    {
    }

    internal SerialPortStreamConnectionContext(
        RjcpSerialPortStream port,
        Stream stream,
        bool ownsStream,
        SerialPortStreamOptions? options = null,
        Action? onClosed = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        _portName = port.PortName;
        _abortOnSerialError = options?.AbortOnSerialError ?? false;
        _onSerialError = options?.OnSerialError;
        _onClosed = onClosed;

        ConnectionId = Guid.NewGuid().ToString("N");
        EndpointDescription = string.Create(
            CultureInfo.InvariantCulture,
            $"SerialPortStream {_portName} ({port.BaudRate},{port.DataBits},{port.Parity},{port.StopBits})");

        var guardedStream = new SerialFaultNormalizingStream(port, _portName, stream, ownsStream);
        try
        {
            Input = PipeReader.Create(guardedStream, new StreamPipeReaderOptions(leaveOpen: true));
            Output = PipeWriter.Create(guardedStream, new StreamPipeWriterOptions(leaveOpen: true));
            _lifetime = new StreamConnectionLifetime(guardedStream, Input, Output, ClosePort);
        }
        catch (Exception)
        {
            // SerialFaultNormalizingStream only owns 'inner' when ownsStream is true; sync ctor must release on failure.
#pragma warning disable MA0045
            guardedStream.Dispose();
#pragma warning restore MA0045
            throw;
        }

        _port.ErrorReceived += OnPortErrorReceived;
    }

    public void Abort(string reason) => _lifetime.Abort();

    public async ValueTask DisposeAsync()
    {
        _port.ErrorReceived -= OnPortErrorReceived;
        try
        {
            await _lifetime.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await _port.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal void HandleSerialError(SerialError errorType)
    {
        try
        {
            _onSerialError?.Invoke(errorType);
        }
        finally
        {
            if (_abortOnSerialError)
            {
                _lifetime.Abort();
            }
        }
    }

    private void OnPortErrorReceived(object? sender, SerialErrorReceivedEventArgs e)
        => HandleSerialError(e.EventType);

    private void ClosePort()
    {
        try { _port.Close(); }
        catch (Exception ex) { Debug.WriteLine($"[SerialPortStreamConnectionContext] Close ignored: {ex.Message}"); }
        finally
        {
            if (Interlocked.Exchange(ref _closedNotified, 1) == 0)
            {
                _onClosed?.Invoke();
            }
        }
    }

    private sealed class SerialFaultNormalizingStream(
        RjcpSerialPortStream port,
        string portName,
        Stream inner,
        bool ownsInner) : Stream
    {
        private int _disposed;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);

        public override int Read(byte[] buffer, int offset, int count)
        {
            try { return inner.Read(buffer, offset, count); }
            catch (Exception ex) when (ShouldNormalize(ex)) { throw WrapDisconnect(ex); }
        }

        public override int Read(Span<byte> buffer)
        {
            try { return inner.Read(buffer); }
            catch (Exception ex) when (ShouldNormalize(ex)) { throw WrapDisconnect(ex); }
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            try { return await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ShouldNormalize(ex) && !cancellationToken.IsCancellationRequested) { throw WrapDisconnect(ex); }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ShouldNormalize(ex) && !cancellationToken.IsCancellationRequested) { throw WrapDisconnect(ex); }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            try { inner.Write(buffer, offset, count); }
            catch (Exception ex) when (ShouldNormalize(ex)) { throw WrapDisconnect(ex); }
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            try { inner.Write(buffer); }
            catch (Exception ex) when (ShouldNormalize(ex)) { throw WrapDisconnect(ex); }
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            try { await inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ShouldNormalize(ex) && !cancellationToken.IsCancellationRequested) { throw WrapDisconnect(ex); }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ShouldNormalize(ex) && !cancellationToken.IsCancellationRequested) { throw WrapDisconnect(ex); }
        }

        public override void Flush()
        {
            try { inner.Flush(); }
            catch (Exception ex) when (ShouldNormalize(ex)) { throw WrapDisconnect(ex); }
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            try { await inner.FlushAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ShouldNormalize(ex) && !cancellationToken.IsCancellationRequested) { throw WrapDisconnect(ex); }
        }

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && ownsInner)
            {
#pragma warning disable IDISP007 // Ownership is explicitly transferred via ownsInner flag
                await inner.DisposeAsync().ConfigureAwait(false);
#pragma warning restore IDISP007
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0 && ownsInner)
            {
#pragma warning disable IDISP007 // Ownership is explicitly transferred via ownsInner flag
                inner.Dispose();
#pragma warning restore IDISP007
            }

            base.Dispose(disposing);
        }

        private bool ShouldNormalize(Exception ex) => ex switch
        {
            IOException => true,
            UnauthorizedAccessException => true,
            ObjectDisposedException => true,
            InvalidOperationException => !IsPortOpen(),
            _ => false
        };

        private bool IsPortOpen()
        {
            try { return port.IsOpen; }
            catch (ObjectDisposedException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private DeviceDisconnectedException WrapDisconnect(Exception ex)
            => new($"SerialPortStream '{portName}' disconnected: {ex.Message}", ex);
    }
}
