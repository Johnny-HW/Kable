namespace Kable.Mqtt.Subscriptions;

using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using MQTTnet.Packets;

public sealed record MqttReceivedMessage(string Topic, ReadOnlyMemory<byte> Payload, MqttQualityOfServiceLevel Qos, bool Retain);

/// <summary>Owns a client; reconnects and restores filters without retransmitting application commands.</summary>
public sealed class MqttSubscriber : IAsyncDisposable
{
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP002:Dispose member", Justification = "Disposed in DisposeCoreAsync via IAsyncDisposable.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP006:Implement IDisposable", Justification = "MqttSubscriber implements IAsyncDisposable and disposes IMqttClient asynchronously after worker shutdown.")]
    private readonly IMqttClient _client;
    private readonly MqttClientOptions _options;
    private readonly Dictionary<string, MqttTopicFilter> _filters;
    private readonly Channel<MqttReceivedMessage> _messages;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeSpan _retryDelay;
    private readonly object _lifetime = new();
    private Task? _worker, _disposal;
    private long _received, _dropped;
    private int _ready, _disposed;
    public bool IsConnected => Volatile.Read(ref _ready) != 0 && _client.IsConnected;
    public Exception? LastError { get; private set; }
    public long ReceivedMessages => Interlocked.Read(ref _received);
    public long DroppedMessages => Interlocked.Read(ref _dropped);
    public ChannelReader<MqttReceivedMessage> Messages => _messages.Reader;

    public MqttSubscriber(MqttClientOptions options, IEnumerable<MqttTopicFilter> filters, int capacity = 1024, TimeSpan? retryDelay = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _options = options;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
        if (_retryDelay <= TimeSpan.Zero || _retryDelay.TotalMilliseconds > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(retryDelay));
        _filters = filters.ToDictionary(f => f.Topic, StringComparer.Ordinal);
        _messages = Channel.CreateBounded<MqttReceivedMessage>(new BoundedChannelOptions(capacity)
        { FullMode = BoundedChannelFullMode.Wait, SingleWriter = true, AllowSynchronousContinuations = false });
        _client = new MqttFactory().CreateMqttClient();
        _client.ApplicationMessageReceivedAsync += OnMessageAsync;
    }

    private Task OnMessageAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        var message = args.ApplicationMessage;
        var owned = new MqttReceivedMessage(message.Topic, message.PayloadSegment.ToArray(), message.QualityOfServiceLevel, message.Retain);
        if (!_messages.Writer.TryWrite(owned)) Interlocked.Increment(ref _dropped);
        Interlocked.Increment(ref _received);
        return Task.CompletedTask;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        using var linked = LinkStopToken(ct);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_worker != null) return;
            await ConnectAndSubscribeAsync(linked.Token).ConfigureAwait(false);
            _worker = RunAsync(_stop.Token);
        }
        finally { _gate.Release(); }
    }

    private async Task ConnectAndSubscribeAsync(CancellationToken ct)
    {
        Volatile.Write(ref _ready, 0);
        if (!_client.IsConnected) await _client.ConnectAsync(_options, ct).ConfigureAwait(false);
        if (_filters.Count > 0)
        {
            var result = await _client.SubscribeAsync(new MqttClientSubscribeOptions { TopicFilters = _filters.Values.ToList() }, ct).ConfigureAwait(false);
            if (result.Items.Any(item => (int)item.ResultCode >= 128)) throw new InvalidOperationException("MQTT broker rejected a subscription.");
        }
        LastError = null;
        Volatile.Write(ref _ready, 1);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_retryDelay, ct).ConfigureAwait(false);
                if (IsConnected) continue;
                await _gate.WaitAsync(ct).ConfigureAwait(false);
                try { await ConnectAndSubscribeAsync(ct).ConfigureAwait(false); }
                catch (Exception error) when (!ct.IsCancellationRequested) { LastError = error; }
                finally { _gate.Release(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* Normal shutdown. */ }
    }

    public async Task UnsubscribeAsync(string topicFilter, CancellationToken ct = default)
    {
        using var linked = LinkStopToken(ct);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_client.IsConnected) await _client.UnsubscribeAsync(new MqttClientUnsubscribeOptions { TopicFilters = [topicFilter] }, linked.Token).ConfigureAwait(false);
            _filters.Remove(topicFilter);
        }
        finally { _gate.Release(); }
    }

    private CancellationTokenSource LinkStopToken(CancellationToken ct)
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifetime)
        {
            Interlocked.Exchange(ref _disposed, 1);
            return new(_disposal ??= DisposeCoreAsync());
        }
    }
    private async Task DisposeCoreAsync()
    {
        var errors = new List<Exception>();
        try { await _stop.CancelAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        try { if (_worker != null) await _worker.ConfigureAwait(false); }
        catch (Exception error) { errors.Add(error); }
        await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _client.ApplicationMessageReceivedAsync -= OnMessageAsync;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                if (_client.IsConnected) await _client.DisconnectAsync(new MqttClientDisconnectOptions(), timeout.Token).ConfigureAwait(false);
            }
            catch (Exception error) { errors.Add(error); }
            try { _client.Dispose(); } catch (Exception error) { errors.Add(error); }
        }
        finally
        {
            _messages.Writer.TryComplete();
            lock (_lifetime) { _stop.Dispose(); }
            _gate.Release();
        }
        if (errors.Count > 0) throw new AggregateException("MQTT shutdown failed after resource cleanup.", errors);
    }
}
