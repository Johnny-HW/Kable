namespace Kable.Transport.SerialPortStream;

using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using RJCP.IO.Ports;
using RjcpSerialPortStream = RJCP.IO.Ports.SerialPortStream;

public sealed class SerialPortStreamConnectionFactory : IConnectionFactory
{
    private readonly SerialPortStreamOptions? _options;
    private readonly TimeProvider _timeProvider;
    private readonly Func<CancellationToken, Task<IConnectionContext>> _open;
    private long _lastClosedTimestamp;
    private int _hasClosedOnce;

    public SerialPortStreamConnectionFactory(
        string portName,
        int baudRate = 9600,
        Parity parity = Parity.None,
        int dataBits = 8,
        StopBits stopBits = StopBits.One)
        : this(new SerialPortStreamOptions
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

    public SerialPortStreamConnectionFactory(SerialPortStreamOptions options)
        : this(options, CreateRealTarget)
    {
    }

    internal SerialPortStreamConnectionFactory(
        SerialPortStreamOptions options,
        Func<SerialPortStreamOptions, ISerialPortStreamSessionTarget> targetFactory)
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

    internal SerialPortStreamConnectionFactory(Func<CancellationToken, Task<IConnectionContext>> open)
    {
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _timeProvider = TimeProvider.System;
    }

    public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await WaitForReconnectCooldownAsync(ct).ConfigureAwait(false);

        var opening = _open(ct);
        try
        {
            return await opening.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _ = CleanupLateConnectionAsync(opening);
            throw;
        }
    }

    internal static RjcpSerialPortStream CreateSerialPortStream(SerialPortStreamOptions options)
    {
        var port = new RjcpSerialPortStream(options.PortName, options.BaudRate, options.DataBits, options.Parity, options.StopBits);
        try
        {
            // RJCP Handshake setter resets DTR/RTS lines; apply explicit DtrEnable/RtsEnable afterward.
            port.Handshake = options.Handshake;
            port.DtrEnable = options.DtrEnable;
            port.RtsEnable = options.RtsEnable;

            if (options.ReadBufferSize is { } readBufferSize)
            {
                port.ReadBufferSize = readBufferSize;
            }

            if (options.WriteBufferSize is { } writeBufferSize)
            {
                port.WriteBufferSize = writeBufferSize;
            }

            if (options.ReadTimeout is { } readTimeout)
            {
                port.ReadTimeout = readTimeout;
            }

            if (options.WriteTimeout is { } writeTimeout)
            {
                port.WriteTimeout = writeTimeout;
            }

            if (options.XOnLimit is { } xOnLimit)
            {
                port.XOnLimit = xOnLimit;
            }

            if (options.XOffLimit is { } xOffLimit)
            {
                port.XOffLimit = xOffLimit;
            }

            return port;
        }
        catch (Exception)
        {
#pragma warning disable MA0045 // Synchronous port factory helper must clean up immediately on property validation failure
            port.Dispose();
#pragma warning restore MA0045
            throw;
        }
    }

    private IConnectionContext OpenPortCore(
        SerialPortStreamOptions options,
        Func<SerialPortStreamOptions, ISerialPortStreamSessionTarget> targetFactory,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target = targetFactory(options);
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
            Debug.WriteLine($"[SerialPortStreamConnectionFactory] Open failed: {ex.Message}");
            target.Release();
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
            await Task.Delay(remaining, _timeProvider, ct).ConfigureAwait(false);
        }
    }

    private static async Task CleanupLateConnectionAsync(Task<IConnectionContext> opening)
    {
        try
        {
            await (await opening.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Opening honored caller cancellation.
        }
        catch (Exception error)
        {
            Trace.TraceError("Canceled SerialPortStream open cleanup: {0}", error);
        }
    }

    private static ISerialPortStreamSessionTarget CreateRealTarget(SerialPortStreamOptions options)
        => new RealSerialPortStreamTarget(options);

    internal interface ISerialPortStreamSessionTarget
    {
        void Open();
        void DiscardInBuffer();
        void DiscardOutBuffer();
        IConnectionContext CreateContext(SerialPortStreamOptions options, Action onClosed);
        void Release();
    }

    private sealed class RealSerialPortStreamTarget(SerialPortStreamOptions targetOptions) : ISerialPortStreamSessionTarget, IDisposable
    {
        private RjcpSerialPortStream? _port;

        public void Open()
        {
            var port = CreateSerialPortStream(targetOptions);
            try
            {
                port.Open();
                Interlocked.Exchange(ref _port, port)?.Dispose();
            }
            catch (Exception)
            {
#pragma warning disable MA0045 // Open runs inside blocking Task.Run thread; clean up immediately on failure
                port.Dispose();
#pragma warning restore MA0045
                throw;
            }
        }

        public void DiscardInBuffer() => (_port ?? throw new ObjectDisposedException(nameof(RjcpSerialPortStream))).DiscardInBuffer();
        public void DiscardOutBuffer() => (_port ?? throw new ObjectDisposedException(nameof(RjcpSerialPortStream))).DiscardOutBuffer();

        public IConnectionContext CreateContext(SerialPortStreamOptions options, Action onClosed)
        {
            var ownedPort = Interlocked.Exchange(ref _port, null)
                ?? throw new ObjectDisposedException(nameof(RjcpSerialPortStream));
            return new SerialPortStreamConnectionContext(ownedPort, ownedPort, ownsStream: false, options, onClosed);
        }

        public void Release() => Dispose();

        public void Dispose()
        {
            Interlocked.Exchange(ref _port, null)?.Dispose();
        }
    }
}
