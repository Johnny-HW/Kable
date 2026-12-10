namespace Kable.Simple;

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Core;
using Kable.Engine;
using Kable.Extensions;
using Kable.Observability;

public static partial class KableSimple
{
    private sealed class KableSimpleClient : IKableSimpleClient
    {
        private readonly IDeviceSession<string> _session;
        private readonly ICommObserver? _observer;
        private readonly TimeSpan _defaultTimeout;
        private readonly CancellationTokenSource _cts = new();
        private Task? _readLoopTask;
        private int _disposed;

        public event Action<string>? LineReceived;
        public event Action<Exception>? ErrorOccurred;
        public event Action<Exception?>? Disconnected;

        public bool IsConnected => _session.IsConnected;
        public CommHealthMetrics HealthMetrics => _session.HealthMetrics;

        public KableSimpleClient(IDeviceSession<string> session, ICommObserver? observer = null, TimeSpan? defaultTimeout = null)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _observer = observer;
            _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(3);
            if (_defaultTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(defaultTimeout));
        }

        internal async ValueTask InitializeAsync(CancellationToken ct)
        {
            try
            {
                await _session.StartAsync(ct).ConfigureAwait(false);
                var token = _cts.Token;
                _readLoopTask = Task.Run(() => ConsumeStreamAsync(token), CancellationToken.None);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[KableSimpleClient] InitializeAsync failed: {ex.Message}");
                await DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        public ValueTask SendLineAsync(string command, CancellationToken ct = default)
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);
            return _session.SendAsync(command, ct);
        }

        public ValueTask<string> QueryAsync(string command, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().FullName);
            var effectiveTimeout = timeout ?? _defaultTimeout;
            return _session.RequestAsync<string>(command, effectiveTimeout, ct);
        }

        private async Task ConsumeStreamAsync(CancellationToken token)
        {
            Exception? terminationReason = null;
            try
            {
                await foreach (var line in _session.Stream.WithCancellation(token).ConfigureAwait(false))
                {
                    try
                    {
                        LineReceived?.Invoke(line);
                    }
                    catch (Exception handlerEx) when (handlerEx is not OutOfMemoryException)
                    {
                        // 사용자 이벤트 핸들러 예외를 삼키지 않고 ErrorOccurred 및 옵저버로 보고
                        ReportError("USER_HANDLER_FAULT", handlerEx);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 정상 취소 / 종료
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // 소켓 리셋, 프로토콜 위반, 타임아웃 등 통신 장애
                terminationReason = ex;
                ReportError("STREAM_FAULT", ex);
            }
            finally
            {
                try
                {
                    Disconnected?.Invoke(terminationReason);
                }
                catch (Exception disconnectEx) when (disconnectEx is not OutOfMemoryException)
                {
                    ReportError("DISCONNECT_HANDLER_FAULT", disconnectEx);
                }
            }
        }

        private void ReportError(string tag, Exception ex)
        {
            _observer?.OnPacketTrace(new PacketTraceRecord(
                DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                tag, ReadOnlyMemory<byte>.Empty, $"{ex.GetType().Name}: {ex.Message}", TimeSpan.Zero, LogLevel.Error));

            try
            {
                ErrorOccurred?.Invoke(ex);
            }
            catch (Exception handlerEx) when (handlerEx is not OutOfMemoryException)
            {
                // ErrorOccurred 핸들러 자체 오류는 무한 재귀를 막기 위해 ErrorOccurred를 재호출하지 않고 observer에 직접 기록
                _observer?.OnPacketTrace(new PacketTraceRecord(
                    DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                    "ERROR_HANDLER_FAULT", ReadOnlyMemory<byte>.Empty,
                    $"{handlerEx.GetType().Name} in ErrorOccurred handler: {handlerEx.Message}",
                    TimeSpan.Zero, LogLevel.Error));
            }
        }

        [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "KableSimpleClient owns the underlying IDeviceSession created for it and disposes it on client teardown.")]
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
#if !NETSTANDARD2_0
                await _cts.CancelAsync().ConfigureAwait(false);
#else
                _cts.Cancel();
#endif
                try
                {
                    await _session.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    if (_readLoopTask != null)
                    {
                        try
                        {
                            await _readLoopTask.ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            ReportError("DISPOSE_READ_LOOP_FAULT", ex);
                        }
                    }
                }
            }
            finally
            {
                _cts.Dispose();
            }
        }
    }
}

