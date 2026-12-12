namespace Kable.Hsms.HsmsGs;

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;

internal sealed class HsmsGsWatchdogs : IDisposable
{
    private readonly HsmsGsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Func<bool> _hasSelectedSession;
    private readonly Action<HsmsProtocolErrorKind, string> _onTimeoutFault;
    private readonly Func<Task> _sendLinktestAsync;
    private readonly object _sync = new();

    private ITimer? _t7Timer;
    private ITimer? _linktestTimer;
    private bool _disposed;

    public HsmsGsWatchdogs(
        HsmsGsOptions options,
        TimeProvider timeProvider,
        Func<bool> hasSelectedSession,
        Action<HsmsProtocolErrorKind, string> onTimeoutFault,
        Func<Task> sendLinktestAsync)
    {
        _options = options;
        _timeProvider = timeProvider;
        _hasSelectedSession = hasSelectedSession;
        _onTimeoutFault = onTimeoutFault;
        _sendLinktestAsync = sendLinktestAsync;
    }

    public void RefreshSelectionState()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (_hasSelectedSession())
            {
                StopT7Core();
                EnsureLinktestCore();
            }
            else
            {
                StopLinktestCore();
                EnsureT7Core();
            }
        }
    }

    public void StopAll()
    {
        lock (_sync)
        {
            StopT7Core();
            StopLinktestCore();
        }
    }

    public void Dispose()
    {
        ITimer? t7;
        ITimer? lt;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            t7 = Interlocked.Exchange(ref _t7Timer, null);
            lt = Interlocked.Exchange(ref _linktestTimer, null);
        }

        t7?.Dispose();
        lt?.Dispose();
    }

    private void EnsureT7Core()
    {
        if (_options.T7NotSelectedTimeout <= TimeSpan.Zero || _t7Timer is not null)
        {
            return;
        }

        var timer = _timeProvider.CreateTimer(
            static state => ((HsmsGsWatchdogs)state!).OnT7Expired(),
            this,
            _options.T7NotSelectedTimeout,
            Timeout.InfiniteTimeSpan);
        Interlocked.Exchange(ref _t7Timer, timer)?.Dispose();
    }

    private void StopT7Core()
        => Interlocked.Exchange(ref _t7Timer, null)?.Dispose();

    private void EnsureLinktestCore()
    {
        if (_options.LinktestInterval <= TimeSpan.Zero || _linktestTimer is not null)
        {
            return;
        }

        var timer = _timeProvider.CreateTimer(
            static state => ((HsmsGsWatchdogs)state!).OnLinktestTick(),
            this,
            _options.LinktestInterval,
            _options.LinktestInterval);
        Interlocked.Exchange(ref _linktestTimer, timer)?.Dispose();
    }

    private void OnLinktestTick()
    {
        if (_disposed || !_hasSelectedSession())
        {
            return;
        }

        _ = ExecuteLinktestSafeAsync();
    }

    private async Task ExecuteLinktestSafeAsync()
    {
        try
        {
            await _sendLinktestAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DeviceTimeoutException or HsmsException)
        {
            _onTimeoutFault(HsmsProtocolErrorKind.LinktestTimeout, $"HSMS-GS active Linktest failed: {ex.Message}");
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException or ObjectDisposedException)
        {
            // Connection already closed
        }
    }

    private void StopLinktestCore()
        => Interlocked.Exchange(ref _linktestTimer, null)?.Dispose();

    private void OnT7Expired()
    {
        lock (_sync)
        {
            if (_disposed || _hasSelectedSession())
            {
                return;
            }

            StopT7Core();
        }

        _onTimeoutFault(
            HsmsProtocolErrorKind.NotSelectedTimeoutT7,
            string.Create(
                CultureInfo.InvariantCulture,
                $"HSMS-GS T7 not-selected timeout ({_options.T7NotSelectedTimeout.TotalMilliseconds:F0} ms) expired."));
    }
}
