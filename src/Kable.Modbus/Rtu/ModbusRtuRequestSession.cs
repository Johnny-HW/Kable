namespace Kable.Modbus.Rtu;

using System.Diagnostics;
using Kable.Core;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Kable.Observability;

/// <summary>Serializes the whole RTU exchange and applies the silent interval before each request.</summary>
internal sealed class ModbusRtuRequestSession : IDeviceSession<ModbusTcpMessage>
{
    private readonly IDeviceSession<ModbusTcpMessage> _inner;
    private readonly TimeSpan _frameDelay;
    private readonly bool _allowBroadcast;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationToken _shutdownToken;
    private long _lastCompleted = Stopwatch.GetTimestamp();
    private int _disposed;

    internal ModbusRtuRequestSession(
        IConnectionFactory factory,
        TimeSpan frameDelay,
        bool allowBroadcast = true)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _inner = new KableSession<ModbusTcpMessage>(factory, new ModbusRtuMasterCodec());
        _frameDelay = frameDelay;
        _allowBroadcast = allowBroadcast;
        _shutdownToken = _shutdown.Token;
    }

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && _inner.IsConnected;
    public CommHealthMetrics HealthMetrics => _inner.HealthMetrics;
    public IAsyncEnumerable<ModbusTcpMessage> Stream => _inner.Stream;

    public async ValueTask StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _inner.StartAsync(ct).ConfigureAwait(false);
        Volatile.Write(ref _lastCompleted, Stopwatch.GetTimestamp());
    }

    public async ValueTask<TResponse> RequestAsync<TResponse>(ModbusTcpMessage request, TimeSpan timeout, CancellationToken ct = default)
    {
        ModbusRtuOptions.ValidateUnit(request.UnitId);
        ModbusRtuOptions.ValidateTimeout(timeout);
        ct.ThrowIfCancellationRequested();
        if (!IsConnected)
        {
            throw new DeviceDisconnectedException("RTU session is not connected.");
        }

        long started = Stopwatch.GetTimestamp();
        using var deadline = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token, _shutdownToken);
        bool entered = false;
        try
        {
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
            entered = true;
            if (!IsConnected)
            {
                throw new DeviceDisconnectedException("RTU session is not connected.");
            }

            await WaitSilentGapAsync(linked.Token).ConfigureAwait(false);

            TimeSpan remaining = timeout - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero)
            {
                throw new DeviceTimeoutException(request.ToString(), timeout);
            }

            try
            {
                return await _inner.RequestAsync<TResponse>(request, remaining, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _lastCompleted, Stopwatch.GetTimestamp());
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new DeviceTimeoutException(request.ToString(), timeout);
        }
        finally
        {
            if (entered)
            {
                _gate.Release();
            }
        }
    }

    public async ValueTask SendAsync(ModbusTcpMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.UnitId != 0)
        {
            throw new NotSupportedException("RTU Master exposes request/response operations for unicast addresses.");
        }

        if (!_allowBroadcast)
        {
            throw new ArgumentOutOfRangeException(nameof(message), "RTU broadcast (unit 0) is disabled.");
        }

        ct.ThrowIfCancellationRequested();
        if (!IsConnected)
        {
            throw new DeviceDisconnectedException("RTU session is not connected.");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownToken);
        bool entered = false;
        try
        {
            await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
            entered = true;
            if (!IsConnected)
            {
                throw new DeviceDisconnectedException("RTU session is not connected.");
            }

            await WaitSilentGapAsync(linked.Token).ConfigureAwait(false);

            try
            {
                await _inner.SendAsync(message, linked.Token).ConfigureAwait(false);
                if (_frameDelay > TimeSpan.Zero)
                {
                    await Task.Delay(_frameDelay, linked.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                Volatile.Write(ref _lastCompleted, Stopwatch.GetTimestamp());
            }
        }
        finally
        {
            if (entered)
            {
                _gate.Release();
            }
        }
    }

    public ValueTask SendUrgentAsync(ModbusTcpMessage message) =>
        throw new NotSupportedException("RTU does not permit bypassing an active exchange.");

    public ValueTask StopAsync() => _inner.StopAsync();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _shutdown.CancelAsync().ConfigureAwait(false);
        await _inner.DisposeAsync().ConfigureAwait(false);
        _shutdown.Dispose();
    }

    private async Task WaitSilentGapAsync(CancellationToken ct)
    {
        TimeSpan remainingGap;
        while ((remainingGap = _frameDelay - Stopwatch.GetElapsedTime(Volatile.Read(ref _lastCompleted))) > TimeSpan.Zero)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remainingGap.TotalMilliseconds)), ct).ConfigureAwait(false);
        }
    }
}
