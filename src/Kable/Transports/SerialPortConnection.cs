namespace Kable.Transports;

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Pipelines;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Core.Transports;
using Kable.Exceptions;

public sealed class SerialPortConnectionContext : IConnectionContext
{
    private readonly SerialPort _port;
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

    public SerialPortConnectionContext(SerialPort port)
        : this(port, port.BaseStream, ownsStream: false, options: null, onClosed: null)
    {
    }

    internal SerialPortConnectionContext(SerialPort port, Stream stream, bool ownsStream = true)
        : this(port, stream, ownsStream, options: null, onClosed: null)
    {
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP001:Dispose created", Justification = "Ownership of guardedStream transfers to StreamConnectionLifetime; disposed on constructor failure.")]
    internal SerialPortConnectionContext(
        SerialPort port,
        Stream stream,
        bool ownsStream,
        SerialPortOptions? options,
        Action? onClosed = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        if (stream is null)
        {
            throw new ArgumentNullException(nameof(stream));
        }

        _abortOnSerialError = options?.AbortOnSerialError ?? false;
        _onSerialError = options?.OnSerialError;
        _onClosed = onClosed;

        ConnectionId = Guid.NewGuid().ToString("N");
        EndpointDescription = $"Serial {port.PortName} ({port.BaudRate},{port.DataBits},{port.Parity},{port.StopBits})";

        var guardedStream = new SerialFaultNormalizingStream(port, stream, ownsStream);
        try
        {
            Input = PipeReader.Create(guardedStream, new StreamPipeReaderOptions(leaveOpen: true));
            Output = PipeWriter.Create(guardedStream, new StreamPipeWriterOptions(leaveOpen: true));
            _lifetime = new StreamConnectionLifetime(guardedStream, Input, Output, ClosePort);
        }
        catch
        {
            guardedStream.Dispose();
            throw;
        }

        _port.ErrorReceived += OnPortErrorReceived;
    }

    public void Abort(string reason) => _lifetime.Abort();

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "SerialPortConnectionContext owns the SerialPort passed to its constructor and disposes it on teardown.")]
    public async ValueTask DisposeAsync()
    {
        _port.ErrorReceived -= OnPortErrorReceived;
        try
        {
            await _lifetime.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _port.Dispose();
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

    private void OnPortErrorReceived(object sender, SerialErrorReceivedEventArgs e)
        => HandleSerialError(e.EventType);

    private void ClosePort()
    {
        try { _port.Close(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            /* Serial port already closed or physical cable unplugged */
        }
        finally
        {
            if (Interlocked.Exchange(ref _closedNotified, 1) == 0)
            {
                _onClosed?.Invoke();
            }
        }
    }

    private sealed class SerialFaultNormalizingStream(SerialPort port, Stream inner, bool ownsInner) : Stream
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

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            try
            {
#if NETSTANDARD2_0
                return await inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
#else
                return await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
#endif
            }
            catch (Exception ex) when (ShouldNormalize(ex) && !cancellationToken.IsCancellationRequested) { throw WrapDisconnect(ex); }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            try { inner.Write(buffer, offset, count); }
            catch (Exception ex) when (ShouldNormalize(ex)) { throw WrapDisconnect(ex); }
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            try
            {
#if NETSTANDARD2_0
                await inner.WriteAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
#else
                await inner.WriteAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
#endif
            }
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

#if !NETSTANDARD2_0
        public override int Read(Span<byte> buffer)
        {
            try { return inner.Read(buffer); }
            catch (Exception ex) when (ShouldNormalize(ex)) { throw WrapDisconnect(ex); }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ShouldNormalize(ex) && !cancellationToken.IsCancellationRequested) { throw WrapDisconnect(ex); }
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            try { inner.Write(buffer); }
            catch (Exception ex) when (ShouldNormalize(ex)) { throw WrapDisconnect(ex); }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ShouldNormalize(ex) && !cancellationToken.IsCancellationRequested) { throw WrapDisconnect(ex); }
        }

        [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Owns inner stream when ownsInner is true.")]
        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && ownsInner)
            {
                await inner.DisposeAsync().ConfigureAwait(false);
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }
#endif

        [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Owns inner stream when ownsInner is true.")]
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0 && ownsInner)
            {
                inner.Dispose();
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
            => new($"Serial port '{port.PortName}' disconnected: {ex.Message}", ex);
    }
}
