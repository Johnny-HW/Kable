namespace Kable.Mqtt;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Mqtt.Outbox;
using Kable.Mqtt.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

/// <summary>
/// MQTTnet 기반 초고속 설비 텔레메트리 발행기.
/// </summary>
public sealed partial class MqttTelemetryPublisher : IMqttTelemetryPublisher
{
    private readonly IMqttClient _client;
    private readonly MqttClientOptions _options;
    private readonly string _topicPrefix;
    private readonly ILogger<MqttTelemetryPublisher>? _logger;
    private readonly bool _ownsClient;
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP002:Dispose member", Justification = "Disposed in DisposeCoreAsync via IAsyncDisposable.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP006:Implement IDisposable", Justification = "MqttTelemetryPublisher implements IMqttTelemetryPublisher (IAsyncDisposable) and disposes owned IMqttClient asynchronously.")]
    private readonly IMqttClient? _ownedClient;
    private readonly MqttOfflineOutbox? _outbox;
    private readonly bool _enableAutoReconnect;
    private readonly TimeSpan _reconnectInitialDelay;
    private readonly TimeSpan _reconnectMaxDelay;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _lifetime = new();
    private Task? _reconnectTask;
    private Task? _disposal;
    private int _isDisposed;
    private long _droppedWhileDisconnected;

    public bool IsConnected => Volatile.Read(ref _isDisposed) == 0 && _client.IsConnected;

    /// <summary>QoS 0 발행 중 연결 끊김으로 드롭된 메시지 수.</summary>
    public long DroppedWhileDisconnected => Interlocked.Read(ref _droppedWhileDisconnected);
    public long DroppedFromOutbox => _outbox?.DroppedFromOutbox ?? 0;
    public int OutboxCount => _outbox?.Count ?? 0;
    public Exception? LastReconnectError { get; private set; }

    public MqttTelemetryPublisher(
        IMqttClient client,
        IOptions<MqttOptions> options,
        ILogger<MqttTelemetryPublisher>? logger = null)
        : this(client, options, logger, ownsClient: false)
    {
    }

    public MqttTelemetryPublisher(
        IMqttClient client,
        IOptions<MqttOptions> options,
        ILogger<MqttTelemetryPublisher>? logger,
        bool ownsClient)
        : this(
            client,
            BuildClientOptions((options ?? throw new ArgumentNullException(nameof(options))).Value),
            options.Value,
            options.Value.TopicPrefix,
            logger,
            ownsClient)
    {
    }

    public MqttTelemetryPublisher(
        IMqttClient client,
        MqttClientOptions options,
        string topicPrefix = "kable/telemetry",
        ILogger<MqttTelemetryPublisher>? logger = null)
        : this(client, options, null, topicPrefix, logger, ownsClient: false)
    {
    }

    public MqttTelemetryPublisher(
        IMqttClient client,
        MqttClientOptions options,
        string topicPrefix,
        ILogger<MqttTelemetryPublisher>? logger,
        bool ownsClient)
        : this(client, options, null, topicPrefix, logger, ownsClient)
    {
    }

    private MqttTelemetryPublisher(
        IMqttClient? client,
        MqttClientOptions options,
        MqttOptions? mqttOptions,
        string topicPrefix,
        ILogger<MqttTelemetryPublisher>? logger,
        bool ownsClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        _topicPrefix = (topicPrefix ?? throw new ArgumentNullException(nameof(topicPrefix))).TrimEnd('/');
        _logger = logger;

        if (mqttOptions != null)
        {
            mqttOptions.Validate();
            _outbox = mqttOptions.OutboxCapacity > 0
                ? new MqttOfflineOutbox(mqttOptions.OutboxCapacity, mqttOptions.OutboxFullMode)
                : null;
            _enableAutoReconnect = mqttOptions.EnableAutoReconnect;
            _reconnectInitialDelay = mqttOptions.ReconnectInitialDelay;
            _reconnectMaxDelay = mqttOptions.ReconnectMaxDelay;
            _timeProvider = mqttOptions.TimeProvider ?? TimeProvider.System;
        }
        else
        {
            _reconnectInitialDelay = TimeSpan.FromMilliseconds(500);
            _reconnectMaxDelay = TimeSpan.FromSeconds(30);
            _timeProvider = TimeProvider.System;
        }

        if (client == null)
        {
            _ownedClient = new MqttFactory().CreateMqttClient();
            _client = _ownedClient;
            _ownsClient = true;
        }
        else
        {
            _client = client;
            _ownsClient = ownsClient;
        }
        _options = options;

        _client.DisconnectedAsync += OnClientDisconnectedAsync;
        _client.ConnectedAsync += OnClientConnectedAsync;
    }

    internal static MqttTelemetryPublisher CreateOwned(
        IOptions<MqttOptions> options,
        ILogger<MqttTelemetryPublisher>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = options.Value;
        return new MqttTelemetryPublisher(
            client: null,
            BuildClientOptions(value),
            value,
            value.TopicPrefix,
            logger,
            ownsClient: true);
    }

    public static MqttTelemetryPublisher CreateTcp(
        string host,
        int port = 1883,
        string clientId = "KablePublisher",
        string topicPrefix = "kable/telemetry",
        ILogger<MqttTelemetryPublisher>? logger = null)
    {
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(host, port)
            .WithClientId(clientId)
            .WithCleanSession(true)
            .Build();

        return new MqttTelemetryPublisher(client: null, options, null, topicPrefix, logger, ownsClient: true);
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        if (!_client.IsConnected)
        {
            await _client.ConnectAsync(_options, linked.Token).ConfigureAwait(false);
        }

        await FlushOutboxAsync(linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 단일 텔레메트리 메트릭을 JSON 형태로 MQTT 브로커에 비동기 발행합니다.
    /// </summary>
    public async Task PublishMetricAsync(
        TelemetryMetric metric,
        MqttQualityOfServiceLevel qos = MqttQualityOfServiceLevel.AtMostOnce,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
        ArgumentNullException.ThrowIfNull(metric);
        ValidatePublishTopicSegment(metric.Name, nameof(metric));
        if (double.IsNaN(metric.Value) || double.IsInfinity(metric.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(metric), metric.Value, "TelemetryMetric.Value must be a finite number.");
        }

        string topic = $"{_topicPrefix}/{metric.Name.TrimStart('/')}";
        if (!_client.IsConnected)
        {
            if (_outbox == null)
            {
                HandleDisconnectedPublish(qos, topic);
                return;
            }

            var buffered = await BuildMetricMessageAsync(topic, metric, qos).ConfigureAwait(false);
            EnqueueOfflineMessage(buffered);
            return;
        }

        var message = await BuildMetricMessageAsync(topic, metric, qos).ConfigureAwait(false);
        await SendOrBufferAsync(message, qos, topic, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 원시(Raw) 바이트 페이로드를 특정 하위 토픽으로 발행합니다.
    /// </summary>
    public async Task PublishRawAsync(
        string subTopic,
        ReadOnlyMemory<byte> payload,
        MqttQualityOfServiceLevel qos = MqttQualityOfServiceLevel.AtMostOnce,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
        ValidatePublishTopicSegment(subTopic, nameof(subTopic));

        string topic = $"{_topicPrefix}/{subTopic.TrimStart('/')}";
        if (!_client.IsConnected)
        {
            if (_outbox == null)
            {
                HandleDisconnectedPublish(qos, topic);
                return;
            }

            EnqueueOfflineMessage(BuildRawMessage(topic, payload, qos));
            return;
        }

        var message = BuildRawMessage(topic, payload, qos);
        await SendOrBufferAsync(message, qos, topic, ct).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifetime)
        {
            return new ValueTask(_disposal ??= DisposeCoreAsync());
        }
    }
}
