namespace Kable.Mqtt;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MQTTnet.Client;

public sealed partial class MqttTelemetryPublisher
{
    private Task OnClientDisconnectedAsync(MqttClientDisconnectedEventArgs args)
    {
        if (_enableAutoReconnect && Volatile.Read(ref _isDisposed) == 0)
        {
            EnsureReconnectLoopStarted();
        }

        return Task.CompletedTask;
    }

    private async Task OnClientConnectedAsync(MqttClientConnectedEventArgs args)
    {
        if (Volatile.Read(ref _isDisposed) != 0 || _outbox is not { Count: > 0 })
        {
            return;
        }

        try
        {
            await FlushOutboxAsync(_shutdown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LastReconnectError = ex;
            if (_logger != null) LogOutboxFlushFailed(_logger, ex);
        }
    }

    private void EnsureReconnectLoopStarted()
    {
        if (Volatile.Read(ref _isDisposed) != 0) return;

        lock (_lifetime)
        {
            if (Volatile.Read(ref _isDisposed) != 0) return;
            if (_reconnectTask == null || _reconnectTask.IsCompleted)
            {
                _reconnectTask = ReconnectLoopAsync(_shutdown.Token);
            }
        }
    }

    private async Task ReconnectLoopAsync(CancellationToken ct)
    {
        int attempt = 0;
        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _isDisposed) == 0)
            {
                if (_client.IsConnected)
                {
                    await FlushOutboxAsync(ct).ConfigureAwait(false);
                    if (_client.IsConnected && (_outbox == null || _outbox.Count == 0))
                    {
                        LastReconnectError = null;
                        return;
                    }
                }

                var delay = ComputeReconnectDelay(attempt, _reconnectInitialDelay, _reconnectMaxDelay);
                await DelayAsync(delay, _timeProvider, ct).ConfigureAwait(false);

                if (ct.IsCancellationRequested || Volatile.Read(ref _isDisposed) != 0) return;

                try
                {
                    if (!_client.IsConnected)
                    {
                        await _client.ConnectAsync(_options, ct).ConfigureAwait(false);
                    }

                    await FlushOutboxAsync(ct).ConfigureAwait(false);
                    if (_client.IsConnected && (_outbox == null || _outbox.Count == 0))
                    {
                        LastReconnectError = null;
                        return;
                    }

                    attempt++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    LastReconnectError = ex;
                    if (_logger != null) LogReconnectFailed(_logger, attempt + 1, ex);
                    attempt++;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task FlushOutboxAsync(CancellationToken ct)
    {
        if (_outbox is not { Count: > 0 }) return;

        await _sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_client.IsConnected) return;
            await _outbox.DrainAsync((message, token) => _client.PublishAsync(message, token), ct).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    internal static TimeSpan ComputeReconnectDelay(
        int attempt,
        TimeSpan initialDelay,
        TimeSpan maxDelay,
        Func<double>? jitterSample = null)
    {
        int clampedAttempt = Math.Clamp(attempt, 0, 30);
        double baseMs = initialDelay.TotalMilliseconds * Math.Pow(2, clampedAttempt);
        double cappedMs = Math.Min(baseMs, maxDelay.TotalMilliseconds);
        double sample = jitterSample != null ? Math.Clamp(jitterSample(), 0.0, 1.0) : Random.Shared.NextDouble();
        double jitteredMs = cappedMs * (0.8 + (0.2 * sample));
        return TimeSpan.FromMilliseconds(Math.Clamp(jitteredMs, 1.0, maxDelay.TotalMilliseconds));
    }

    private static async Task DelayAsync(TimeSpan delay, TimeProvider timeProvider, CancellationToken ct)
    {
        if (delay <= TimeSpan.Zero) return;
        await Task.Delay(delay, timeProvider, ct).ConfigureAwait(false);
    }

    private async Task DisposeCoreAsync()
    {
        Interlocked.Exchange(ref _isDisposed, 1);

        _client.DisconnectedAsync -= OnClientDisconnectedAsync;
        _client.ConnectedAsync -= OnClientConnectedAsync;

        try { await _shutdown.CancelAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"[MqttTelemetryPublisher] Shutdown cancel ignored: {ex.Message}");
        }

        Task? reconnectTask;
        lock (_lifetime) { reconnectTask = _reconnectTask; }
        if (reconnectTask != null)
        {
            try { await reconnectTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { /* Expected on shutdown. */ }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Debug.WriteLine($"[MqttTelemetryPublisher] Reconnect shutdown error: {ex.Message}");
            }
        }

        if (_ownsClient)
        {
            if (_client.IsConnected)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await _client.DisconnectAsync(new MqttClientDisconnectOptions(), timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (_logger != null) LogDisconnectError(_logger, ex);
                    System.Diagnostics.Debug.WriteLine($"[MqttTelemetryPublisher] Disconnect error on shutdown: {ex.Message}");
                }
            }

            if (_ownedClient != null)
            {
                _ownedClient.Dispose();
            }
            else if (_ownsClient)
            {
                DisposeInjectedOwnedClient();
            }
        }

        _sendGate.Dispose();
        _shutdown.Dispose();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Public constructor with explicit ownsClient=true transfers IMqttClient ownership.")]
    private void DisposeInjectedOwnedClient() => _client.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropping QoS 0 MQTT message to '{Topic}' because MQTT client is disconnected.")]
    private static partial void LogDroppedWhileDisconnected(ILogger logger, string topic);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MQTT disconnect error during publisher shutdown.")]
    private static partial void LogDisconnectError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MQTT offline outbox rejected message to '{Topic}' because outbox is full.")]
    private static partial void LogOutboxRejected(ILogger logger, string topic);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Buffered MQTT message to '{Topic}' after publish failed while disconnected.")]
    private static partial void LogPublishBuffered(ILogger logger, string topic, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MQTT reconnect attempt {Attempt} failed.")]
    private static partial void LogReconnectFailed(ILogger logger, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "MQTT outbox flush on connect failed.")]
    private static partial void LogOutboxFlushFailed(ILogger logger, Exception exception);
}
