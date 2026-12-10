namespace Kable.Modbus.Slave;

using System;
using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Core;
using Kable.Modbus.Messages;
using Kable.Modbus.Rtu;
using Kable.Transports;

/// <summary>Single-bus Modbus-RTU slave filtering <see cref="UnitId"/> and suppressing replies to Broadcast (UnitId 0).</summary>
public sealed class ModbusRtuSlave : IAsyncDisposable
{
    private readonly IConnectionContext? _injectedConnection;
    private readonly IConnectionFactory? _factory;
    private readonly IConnectionListener? _listener;
    private readonly ModbusRtuCodec _codec = new();
    private readonly object _sync = new();
    private Func<Task>? _cancelLoop;
    private IConnectionContext? _ownedConnection;
    private Task? _loopTask;
    private Task? _disposeTask;
    private long _runEpoch;
    private long _stopEpoch;
    private int _running;

    public IModbusRegisterStore Store { get; }
    public byte UnitId { get; }
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    public ModbusRtuSlave(IModbusRegisterStore store, IConnectionContext connection, byte unitId = 1)
        : this(store, unitId)
    {
        _injectedConnection = connection ?? throw new ArgumentNullException(nameof(connection));
    }

    public ModbusRtuSlave(IModbusRegisterStore store, IConnectionFactory connectionFactory, byte unitId = 1)
        : this(store, unitId)
    {
        _factory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public ModbusRtuSlave(IModbusRegisterStore store, IConnectionListener listener, byte unitId = 1)
        : this(store, unitId)
    {
        _listener = listener ?? throw new ArgumentNullException(nameof(listener));
    }

    public ModbusRtuSlave(IModbusRegisterStore store, ModbusRtuOptions options)
        : this(
            store,
            CreateSerialFactory(options),
            (options ?? throw new ArgumentNullException(nameof(options))).DefaultUnitId)
    {
    }

    private ModbusRtuSlave(IModbusRegisterStore store, byte unitId)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
        ModbusRtuOptions.ValidateUnit(unitId);
        UnitId = unitId;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        long epoch;
        lock (_sync)
        {
            if (_disposeTask != null) throw new ObjectDisposedException(nameof(ModbusRtuSlave));
            if (_running != 0) throw new InvalidOperationException("ModbusRtuSlave is already running.");
            epoch = ++_runEpoch;
            Volatile.Write(ref _running, 1);
        }

        try
        {
            if (_factory != null)
            {
                _ownedConnection = await _factory.ConnectAsync(ct).ConfigureAwait(false);
                _loopTask = Task.Run(() => RunOwnedLoopAsync(epoch, token => ServeConnectionAsync(_ownedConnection, token)), CancellationToken.None);
            }
            else if (_injectedConnection != null)
            {
                _loopTask = Task.Run(() => RunOwnedLoopAsync(epoch, token => ServeConnectionAsync(_injectedConnection, token)), CancellationToken.None);
            }
            else if (_listener != null)
            {
                _loopTask = Task.Run(() => RunOwnedLoopAsync(epoch, token => AcceptLoopAsync(_listener, token)), CancellationToken.None);
            }
        }
        catch
        {
            lock (_sync) Volatile.Write(ref _running, 0);
            throw;
        }
    }

    private async Task RunOwnedLoopAsync(long epoch, Func<CancellationToken, Task> body)
    {
        using var cts = new CancellationTokenSource();
        bool alreadyStopped;
        lock (_sync)
        {
            alreadyStopped = _stopEpoch >= epoch || _disposeTask != null;
            if (!alreadyStopped) _cancelLoop = cts.CancelAsync;
        }
        if (alreadyStopped) return;

        try { await body(cts.Token).ConfigureAwait(false); }
        finally
        {
            lock (_sync) _cancelLoop = null;
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        Func<Task>? cancelLoop;
        Task? loopTask;
        IConnectionContext? owned;
        lock (_sync)
        {
            Volatile.Write(ref _running, 0);
            _stopEpoch = _runEpoch;
            cancelLoop = _cancelLoop;
            _cancelLoop = null;
            loopTask = _loopTask;
            _loopTask = null;
            owned = _ownedConnection;
            _ownedConnection = null;
        }

        if (cancelLoop != null)
        {
            try { await cancelLoop().ConfigureAwait(false); }
            catch (ObjectDisposedException) { /* Loop completed and disposed its CTS. */ }
        }
        if (owned != null) await owned.DisposeAsync().ConfigureAwait(false);
        if (loopTask != null) await loopTask.WaitAsync(ct).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync) return new ValueTask(_disposeTask ??= StopAsync(CancellationToken.None));
    }

    private async Task AcceptLoopAsync(IConnectionListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            IConnectionContext connection;
            try
            {
                connection = await listener.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("ModbusRtuSlave accept failed: {0}", ex.Message);
                break;
            }

            try
            {
                await using (connection.ConfigureAwait(false))
                {
                    await ServeConnectionAsync(connection, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ServeConnectionAsync(IConnectionContext connection, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.ConnectionClosed);
        CancellationToken token = linked.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                ReadResult read = await connection.Input.ReadAsync(token).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = read.Buffer;

                while (!buffer.IsEmpty)
                {
                    long before = buffer.Length;
                    if (_codec.TryDecode(ref buffer, out ReadOnlyMemory<byte> frame))
                    {
                        await HandleFrameAsync(connection, frame, token).ConfigureAwait(false);
                    }
                    else if (buffer.Length >= before)
                    {
                        break;
                    }
                }

                connection.Input.AdvanceTo(buffer.Start, buffer.End);
                if (read.IsCompleted || read.IsCanceled)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Normal shutdown or connection close.
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async ValueTask HandleFrameAsync(
        IConnectionContext connection,
        ReadOnlyMemory<byte> frame,
        CancellationToken ct)
    {
        ReadOnlySpan<byte> adu = frame.Span[..^2];
        if (adu.Length < 2)
        {
            return;
        }

        byte requestUnit = adu[0];
        if (requestUnit != UnitId && requestUnit != 0)
        {
            return;
        }

        byte functionCode = adu[1];
        if (requestUnit == 0 && !IsBroadcastWriteFunction(functionCode))
        {
            return;
        }

        var request = new ModbusTcpMessage(0, requestUnit, functionCode, frame.Slice(2, adu.Length - 2));
        ModbusTcpMessage response = ModbusSlaveRequestHandler.Process(Store, request);

        if (requestUnit == 0)
        {
            // Broadcast requests never produce a reply frame on the RS-485 bus.
            return;
        }

        byte[] responsePdu = new byte[2 + response.Payload.Length];
        responsePdu[0] = response.UnitId;
        responsePdu[1] = response.FunctionCode;
        response.Payload.Span.CopyTo(responsePdu.AsSpan(2));

        _codec.Encode(responsePdu, connection.Output);
        await connection.Output.FlushAsync(ct).ConfigureAwait(false);
    }

    private static bool IsBroadcastWriteFunction(byte functionCode) =>
        functionCode is 0x05 or 0x06 or 0x0F or 0x10 or 0x16;

    private static SerialPortConnectionFactory CreateSerialFactory(ModbusRtuOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.GetFrameDelay();
        return new SerialPortConnectionFactory(options.ToSerialPortOptions());
    }
}
