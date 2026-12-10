namespace Kable.Transports;

using System;
using System.Diagnostics;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

public sealed class SerialPortConnectionFactory : IConnectionFactory
{
    private readonly SerialPortOptions? _options;
    private readonly TimeProvider _timeProvider;
    private readonly Func<CancellationToken, Task<IConnectionContext>> _open;
    private long _lastClosedTimestamp;
    private int _hasClosedOnce;

    public SerialPortConnectionFactory(string portName, int baudRate = 9600, Parity parity = Parity.None,
        int dataBits = 8, StopBits stopBits = StopBits.One)
        : this(new SerialPortOptions
        {
            PortName = portName,
            BaudRate = baudRate,
            Parity = parity,
            DataBits = dataBits,
            StopBits = stopBits,
            DtrEnable = false,
            RtsEnable = false
        })
    {
    }

    public SerialPortConnectionFactory(SerialPortOptions options)
        : this(options, CreateRealTarget)
    {
    }

    internal SerialPortConnectionFactory(
        SerialPortOptions options,
        Func<SerialPortOptions, ISerialPortSessionTarget> targetFactory)
    {
        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        if (targetFactory is null)
        {
            throw new ArgumentNullException(nameof(targetFactory));
        }

        _options = options.Snapshot();
        _timeProvider = _options.TimeProvider ?? TimeProvider.System;
        _open = ct => Task.Run(() => OpenPortCore(_options, targetFactory, ct), ct);
    }

    internal SerialPortConnectionFactory(Func<CancellationToken, Task<IConnectionContext>> open)
    {
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _timeProvider = TimeProvider.System;
    }

    public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await WaitForReconnectCooldownAsync(ct).ConfigureAwait(false);

        var opening = _open(ct);
        var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
#if NET8_0_OR_GREATER
        await using (ct.Register(() => canceled.TrySetResult(true)).ConfigureAwait(false))
#else
        using (ct.Register(() => canceled.TrySetResult(true)))
#endif
        {
            if (await Task.WhenAny(opening, canceled.Task).ConfigureAwait(false) != opening || ct.IsCancellationRequested)
            {
                _ = CleanupLateConnectionAsync(opening);
                throw new OperationCanceledException(ct);
            }
        }

        return await opening.ConfigureAwait(false);
    }

    internal static SerialPort CreateSerialPort(SerialPortOptions options)
    {
        var port = new SerialPort(options.PortName, options.BaudRate, options.Parity, options.DataBits, options.StopBits)
        {
            DtrEnable = options.DtrEnable,
            RtsEnable = options.RtsEnable,
            Handshake = options.Handshake
        };

        if (options.ReadBufferSize is { } readBufferSize)
        {
            port.ReadBufferSize = readBufferSize;
        }

        if (options.WriteBufferSize is { } writeBufferSize)
        {
            port.WriteBufferSize = writeBufferSize;
        }

        return port;
    }

    private IConnectionContext OpenPortCore(
        SerialPortOptions options,
        Func<SerialPortOptions, ISerialPortSessionTarget> targetFactory,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var target = targetFactory(options);
        try
        {
            target.Open();
            if (options.DiscardBuffersOnOpen)
            {
                target.DiscardInBuffer();
                target.DiscardOutBuffer();
            }

            ct.ThrowIfCancellationRequested();
            return target.CreateContext(options, MarkClosed);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SerialPortConnectionFactory] Open failed: {ex.Message}");
            throw;
        }
    }

    private void MarkClosed()
    {
        Volatile.Write(ref _lastClosedTimestamp, _timeProvider.GetTimestamp());
        Volatile.Write(ref _hasClosedOnce, 1);
    }

    private async Task WaitForReconnectCooldownAsync(CancellationToken ct)
    {
        if (_options is null || _options.ReconnectCooldown <= TimeSpan.Zero || Volatile.Read(ref _hasClosedOnce) == 0)
        {
            return;
        }

        var elapsed = _timeProvider.GetElapsedTime(Volatile.Read(ref _lastClosedTimestamp));
        var remaining = _options.ReconnectCooldown - elapsed;
        if (remaining > TimeSpan.Zero)
        {
            await DelayAsync(remaining, _timeProvider, ct).ConfigureAwait(false);
        }
    }

    private static async Task DelayAsync(TimeSpan delay, TimeProvider timeProvider, CancellationToken ct)
    {
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

#if NET8_0_OR_GREATER
        await Task.Delay(delay, timeProvider, ct).ConfigureAwait(false);
#else
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (timeProvider.CreateTimer(
            static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true),
            tcs,
            delay,
            Timeout.InfiniteTimeSpan).ConfigureAwait(false))
        {
            using var reg = ct.Register(
                static state => ((TaskCompletionSource<bool>)state!).TrySetCanceled(),
                tcs);
            await tcs.Task.ConfigureAwait(false);
        }
#endif
    }

    private static async Task CleanupLateConnectionAsync(Task<IConnectionContext> opening)
    {
        try { await (await opening.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false); }
        catch (OperationCanceledException) { /* Opening honored the caller's cancellation. */ }
        catch (Exception error) { Trace.TraceError("Canceled serial open cleanup: {0}", error); }
    }

    private static ISerialPortSessionTarget CreateRealTarget(SerialPortOptions options)
        => new RealSerialPortTarget(options);

    internal interface ISerialPortSessionTarget : IDisposable
    {
        void Open();
        void DiscardInBuffer();
        void DiscardOutBuffer();
        IConnectionContext CreateContext(SerialPortOptions options, Action onClosed);
        void Release();
    }

    private sealed class RealSerialPortTarget(SerialPortOptions options) : ISerialPortSessionTarget
    {
        private SerialPort? _port = CreateSerialPort(options);

        public void Open() => (_port ?? throw new ObjectDisposedException(nameof(SerialPort))).Open();
        public void DiscardInBuffer() => (_port ?? throw new ObjectDisposedException(nameof(SerialPort))).DiscardInBuffer();
        public void DiscardOutBuffer() => (_port ?? throw new ObjectDisposedException(nameof(SerialPort))).DiscardOutBuffer();

        public IConnectionContext CreateContext(SerialPortOptions options, Action onClosed)
        {
            var ownedPort = Interlocked.Exchange(ref _port, null)
                ?? throw new ObjectDisposedException(nameof(SerialPort));
            return new SerialPortConnectionContext(ownedPort, ownedPort.BaseStream, ownsStream: false, options, onClosed);
        }

        public void Release()
        {
            Interlocked.Exchange(ref _port, null)?.Dispose();
        }

        public void Dispose() => Release();
    }
}
