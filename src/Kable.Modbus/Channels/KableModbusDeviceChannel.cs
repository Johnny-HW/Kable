namespace Kable.Channels;

using System;
using System.IO;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Core;
using Kable.Exceptions;
using Kable.Transports;

/// <summary>Serialized Modbus RTU channel with safe-close after an in-flight failure.</summary>
public sealed class KableModbusDeviceChannel : IKableModbusChannel
{
    private readonly IConnectionFactory _factory;
    private readonly ModbusRtuCodec _codec = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateSync = new();
    private readonly string _unitId;
    private IConnectionContext? _context;
    private Func<Task>? _cancelActive;
    private Task? _disposeTask;
    private bool _disposed;
    private int _closing;

    public bool IsOpen
    {
        get
        {
            lock (_stateSync)
                return _context is { } context && !context.ConnectionClosed.IsCancellationRequested;
        }
    }
    public string UnitId => _unitId;

    public KableModbusDeviceChannel(string portName, int baudRate = 19200,
        Parity parity = Parity.None, int dataBits = 8, StopBits stopBits = StopBits.One,
        string unitId = "ModbusDevice")
        : this(new SerialPortConnectionFactory(portName, baudRate, parity, dataBits, stopBits), unitId) { }

    public KableModbusDeviceChannel(IConnectionFactory factory, string unitId = "ModbusDevice")
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _unitId = unitId;
    }

    private CancellationTokenSource BeginOperation(CancellationToken ct, out Action detach)
    {
        var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_stateSync)
        {
            if (_disposed)
            {
                operation.Dispose();
                throw new ObjectDisposedException(nameof(KableModbusDeviceChannel));
            }
            if (_closing != 0)
            {
                operation.Dispose();
                throw new DeviceDisconnectedException("Channel is closing.");
            }
#if !NETSTANDARD2_0
            _cancelActive = () => operation.CancelAsync();
#else
            _cancelActive = () => { operation.Cancel(); return Task.CompletedTask; };
#endif
        }
        detach = EndOperation;
        return operation;
    }

    private void EndOperation()
    {
        lock (_stateSync)
        {
            _cancelActive = null;
        }
    }

    public async Task OpenAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var operation = BeginOperation(ct, out var detach);
            try
            {
                if (_context != null && !_context.ConnectionClosed.IsCancellationRequested) return;
                await ReleaseContextAsync(false).ConfigureAwait(false);
                var context = await _factory.ConnectAsync(operation.Token).ConfigureAwait(false);
                lock (_stateSync) _context = context;
                if (operation.IsCancellationRequested)
                {
                    await ReleaseContextAsync(true).ConfigureAwait(false);
                    operation.Token.ThrowIfCancellationRequested();
                }
            }
            finally { detach(); }
        }
        finally { _gate.Release(); }
    }

    public Task CloseAsync(CancellationToken ct = default) => CloseCoreAsync(ct, false);

    private async Task CloseCoreAsync(CancellationToken ct, bool disposing)
    {
        ct.ThrowIfCancellationRequested();
        Func<Task>? cancelActive;
        lock (_stateSync)
        {
            if (_disposed && !disposing) return;
            if (disposing) _disposed = true;
            _closing++;
            cancelActive = _cancelActive;
        }
        if (cancelActive != null)
        {
            try
            {
                await cancelActive().ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { /* Operation completed concurrently before close could cancel it. */ }
        }
        bool entered = false;
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            await ReleaseContextAsync(false).ConfigureAwait(false);
        }
        finally
        {
            lock (_stateSync) _closing--;
            if (entered) _gate.Release();
        }
    }

    public async ValueTask<byte[]> SendAndReceiveFrameAsync(byte[] requestPdu, TimeSpan timeout,
        CancellationToken ct = default)
    {
        if (requestPdu == null) throw new ArgumentNullException(nameof(requestPdu));
        ct.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(timeout);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        bool entered = false;
        bool started = false;
        Action? detach = null;
        try
        {
            await _gate.WaitAsync(wait.Token).ConfigureAwait(false);
            entered = true;
            using var operation = BeginOperation(wait.Token, out detach);
            var context = _context ?? throw new InvalidOperationException(
                $"Channel is not open for unit '{_unitId}'. Call OpenAsync() first.");
            if (context.ConnectionClosed.IsCancellationRequested)
            {
                await ReleaseContextAsync(true).ConfigureAwait(false);
                throw new DeviceDisconnectedException("Modbus connection was closed.");
            }
            using var io = CancellationTokenSource.CreateLinkedTokenSource(operation.Token, context.ConnectionClosed);
            io.Token.ThrowIfCancellationRequested();
            started = true;
            _codec.Encode(requestPdu, context.Output);
            await FlushOutputAsync(context, io.Token).ConfigureAwait(false);
            return await ReadResponseFrameAsync(context, io.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            if (started) await ReleaseContextAsync(true).ConfigureAwait(false);
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ex.Message, ex, ct);
            if (deadline.IsCancellationRequested) throw new DeviceTimeoutException($"Modbus:{_unitId}", timeout, ex);
            throw new DeviceDisconnectedException("Modbus connection was closed.", ex);
        }
        catch (Exception ex)
        {
            if (started) await ReleaseContextAsync(true).ConfigureAwait(false);
            if (started && (ex is IOException || ex is ObjectDisposedException))
                throw new DeviceDisconnectedException("Modbus connection failed.", ex);
            throw;
        }
        finally
        {
            detach?.Invoke();
            if (entered) { _gate.Release(); }
        }
    }

    private static async ValueTask FlushOutputAsync(IConnectionContext context, CancellationToken ioToken)
    {
        var flush = await context.Output.FlushAsync(ioToken).ConfigureAwait(false);
        if (flush.IsCanceled) throw new OperationCanceledException(ioToken);
        if (flush.IsCompleted) throw new DeviceDisconnectedException("Modbus output completed.");
    }

    private async ValueTask<byte[]> ReadResponseFrameAsync(IConnectionContext context, CancellationToken ioToken)
    {
        while (true)
        {
            var result = await context.Input.ReadAsync(ioToken).ConfigureAwait(false);
            var buffer = result.Buffer;
            bool decoded = false;
            try
            {
                if (result.IsCanceled) throw new OperationCanceledException(ioToken);
                long previousLength;
                do
                {
                    previousLength = buffer.Length;
                    if (_codec.TryDecode(ref buffer, out var response))
                    {
                        decoded = true;
                        return response.ToArray();
                    }
                } while (!buffer.IsEmpty && buffer.Length < previousLength);
                if (result.IsCompleted) throw new DeviceDisconnectedException("Modbus input completed.");
            }
            finally { context.Input.AdvanceTo(buffer.Start, decoded ? buffer.Start : buffer.End); }
        }
    }

    private async Task ReleaseContextAsync(bool preserveFailure)
    {
        IConnectionContext? context;
        lock (_stateSync)
        {
            context = _context;
            _context = null;
        }
        if (context == null) return;
        Exception? abortError = null;
        try { context.Abort("Modbus channel closed."); }
        catch (Exception ex) { abortError = ex; }
        try { await context.DisposeAsync().ConfigureAwait(false); }
        catch (Exception) when (preserveFailure) { return; }
        if (abortError != null && !preserveFailure) throw abortError;
    }

    public ValueTask DisposeAsync()
    {
        lock (_stateSync)
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            await CloseCoreAsync(CancellationToken.None, true).ConfigureAwait(false);
        }
        finally
        {
            EndOperation();
            _gate.Dispose();
        }
    }
}
