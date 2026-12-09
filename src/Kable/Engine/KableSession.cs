namespace Kable.Engine;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Core;
using Kable.Observability;

public sealed partial class KableSession<TMessage> : IDeviceSession<TMessage>, IRequestTimeoutProvider
{
    private readonly IConnectionFactory _connectionFactory;
    private readonly IProtocolCodec<TMessage> _codec;
    private readonly Decoding.FrameDecoder<TMessage> _decoder;
    private readonly ICommObserver? _observer;
    private readonly KableSessionOptions<TMessage> _sessionOptions;
    private readonly HeartbeatOptions<TMessage>? _heartbeatOptions;
    private readonly TimeProvider _timeProvider;
    private readonly Alarms.AlarmSpoolWorker<TMessage> _alarmSpool;
    private readonly Lifecycle.SessionLifecycleCoordinator _lifecycle = new();
    private readonly CommHealthTracker _healthTracker = new();

    private IConnectionContext? _context;
    private Task? _readLoopTask;
    private Task? _deliveryTask;
    private Task? _outboundPumpTask;
    private Task? _heartbeatTask;
    private long _lastInboundTicks;

    public string DeviceId { get; }
    public TimeSpan DefaultRequestTimeout { get; internal set; } = TimeSpan.FromSeconds(3);
    public bool IsConnected => State == SessionLifecycleState.Running && _lifecycle.IsConnectedFlag;
    public CommHealthMetrics HealthMetrics => _healthTracker.GetMetricsSnapshot();

    /// <summary>
    /// 세션 종료 후 또는 실시간 알람 스풀 워커 처리 결과 집계 리포트 (저장 완료, 저장 여부 불명, 미처리)
    /// </summary>
    public AlarmSpoolSummary SpoolSummary => _alarmSpool.Summary;

    public KableSession(
        IConnectionFactory connectionFactory,
        IProtocolCodec<TMessage> codec,
        KableSessionOptions<TMessage> options)
        : this(connectionFactory, codec, null, null, "DEFAULT", options)
    {
    }

    public KableSession(
        IConnectionFactory connectionFactory,
        IProtocolCodec<TMessage> codec,
        ICommObserver? observer = null,
        HeartbeatOptions<TMessage>? heartbeatOptions = null,
        string deviceId = "DEFAULT",
        KableSessionOptions<TMessage>? sessionOptions = null)
    {
        _connectionFactory = connectionFactory;
        _codec = codec;
        _heartbeatOptions = heartbeatOptions;
        _timeProvider = heartbeatOptions?.TimeProvider ?? TimeProvider.System;
        _responses = new Messaging.ResponseRouter<TMessage>(codec, _timeProvider, OnConnectionClosed);
        _decoder = new Decoding.FrameDecoder<TMessage>(codec);
        _observer = observer == null ? null : new SessionCommObserver(observer, deviceId ?? "DEFAULT");
        DeviceId = deviceId ?? "DEFAULT";
        _sessionOptions = (sessionOptions ?? new KableSessionOptions<TMessage>()).Snapshot();

        _alarmSpool = new Alarms.AlarmSpoolWorker<TMessage>(_sessionOptions, _observer,
            error => QueueCleanup(error));

        _alarmChannel = new Streaming.AlarmInboundChannel<TMessage>(
            _sessionOptions, _alarmSpool, _observer, QueueCleanup);

        _delivery = new Streaming.InboundDelivery<TMessage>(_sessionOptions.InboundQueueCapacity,
            _sessionOptions.InboundDeliveryCapacity, _sessionOptions.TelemetryOverflowMode, message =>
                _observer?.OnPacketTrace(new PacketTraceRecord(DateTime.UtcNow, PacketDirection.Rx,
                    TrafficKind.PeriodicTelemetry, "TELEMETRY_DROPPED", ReadOnlyMemory<byte>.Empty,
                    message?.ToString(), TimeSpan.Zero, LogLevel.Warning)));

        _streamMultiplexer = new Streaming.SessionStreamMultiplexer<TMessage>(
            _alarmChannel.Reader, _delivery.Stream.Reader, () => _lifecycle.DisconnectReason,
            _lifecycle.SessionToken);
    }
}
