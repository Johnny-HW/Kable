namespace Kable.Extensions;

using System;
using System.IO.Ports;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Configuration;
using Kable.Core;
using Kable.Engine;
using Kable.Observability;
using Kable.Transport.Ipc;
using Kable.Transports;
using Kable.Transports.Simulators;

public sealed class KableClientBuilder<TMessage>
{
    private IConnectionFactory? _factory;
    private IProtocolCodec<TMessage>? _codec;
    private ICommObserver? _observer;
    private string _deviceId = "DEFAULT";
    private TimeSpan _defaultRequestTimeout = TimeSpan.FromSeconds(3);
    private KableSessionOptions<TMessage>? _sessionOptions;
    private HeartbeatOptions<TMessage>? _heartbeatOptions;

    /// <summary>
    /// KableDeviceOptions 설정 객체를 주입하여 전송 계층 및 장비 ID를 일괄 바인딩합니다.
    /// </summary>
    public KableClientBuilder<TMessage> UseOptions(KableDeviceOptions options)
    {
#if NET6_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(options);
#else
        if (options == null) throw new ArgumentNullException(nameof(options));
#endif
        if (options.DefaultRequestTimeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), options.DefaultRequestTimeoutMs,
                $"{nameof(KableDeviceOptions.DefaultRequestTimeoutMs)} must be positive.");
        _defaultRequestTimeout = TimeSpan.FromMilliseconds(options.DefaultRequestTimeoutMs);

        _deviceId = options.DeviceId ?? "DEFAULT";

        int connectTimeout = options.ConnectTimeoutMs;
        if (connectTimeout <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), connectTimeout,
                $"{nameof(KableDeviceOptions.ConnectTimeoutMs)} must be positive.");

        switch (options.GetTransportKind())
        {
            case KableTransportKind.Tcp:
                UseTcp(options.Host, options.Port, options.ToTcpTransportOptions(connectTimeout));
                break;

            case KableTransportKind.SerialPort:
                UseSerialPort(options.ToSerialPortOptions());
                break;

            case KableTransportKind.NamedPipe:
                UseNamedPipe(options.PipeName, options.ServerName, connectTimeout);
                break;

            case KableTransportKind.Simulator:
                UseSimulator(sim => { });
                break;

            default:
                throw new NotSupportedException($"지원되지 않는 Transport 유형입니다: '{options.Transport}'. (Tcp, Serial, NamedPipe, Simulator 지원)");
        }

        return this;
    }

    /// <summary>
    /// KableDeviceOptions 설정 객체를 주입합니다. (UseOptions의 별칭)
    /// </summary>
    public KableClientBuilder<TMessage> WithOptions(KableDeviceOptions options) => UseOptions(options);

    public KableClientBuilder<TMessage> UseDeviceId(string deviceId)
    {
        _deviceId = deviceId ?? "DEFAULT";
        return this;
    }

    public KableClientBuilder<TMessage> WithDeviceId(string deviceId)
    {
        _deviceId = deviceId ?? "DEFAULT";
        return this;
    }

    public KableClientBuilder<TMessage> UseTcp(string host, int port, int connectTimeoutMs = 0)
    {
        _factory = new TcpConnectionFactory(host, port, connectTimeoutMs);
        return this;
    }

    public KableClientBuilder<TMessage> UseTcp(string host, int port, TcpTransportOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        _factory = new TcpConnectionFactory(host, port, options);
        return this;
    }

    public KableClientBuilder<TMessage> UseSerialPort(
        string portName,
        int baudRate = 9600,
        Parity parity = Parity.None,
        int dataBits = 8,
        StopBits stopBits = StopBits.One)
    {
        _factory = new SerialPortConnectionFactory(portName, baudRate, parity, dataBits, stopBits);
        return this;
    }

    public KableClientBuilder<TMessage> UseSerialPort(SerialPortOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        _factory = new SerialPortConnectionFactory(options);
        return this;
    }

    public KableClientBuilder<TMessage> UseNamedPipe(string pipeName, string serverName = ".", int timeoutMs = 5000, bool currentUserOnly = true)
    {
        _factory = new IpcNamedPipeClientFactory(pipeName, serverName, timeoutMs, currentUserOnly);
        return this;
    }

    /// <summary>
    /// 실물 하드웨어 없이 인메모리 루프백 시뮬레이터로 통신을 모사합니다.
    /// </summary>
    public KableClientBuilder<TMessage> UseSimulator(Action<MockHardwareSimulator> configure)
    {
        if (configure == null) throw new ArgumentNullException(nameof(configure));
        _factory = new SimulatorConnectionFactory(configure);
        return this;
    }

    public KableClientBuilder<TMessage> UseConnectionFactory(IConnectionFactory factory)
    {
        _factory = factory;
        return this;
    }

    public KableClientBuilder<TMessage> UseCodec(IProtocolCodec<TMessage> codec)
    {
        _codec = codec;
        return this;
    }

    public KableClientBuilder<TMessage> UseObserver(ICommObserver observer)
    {
        _observer = observer;
        return this;
    }

    public KableClientBuilder<TMessage> WithObserver(ICommObserver observer)
    {
        _observer = observer;
        return this;
    }

    /// <summary>Configures inbound queues and alarm overflow handling before Build.</summary>
    public KableClientBuilder<TMessage> UseSessionOptions(KableSessionOptions<TMessage> options)
    {
        _sessionOptions = options ?? throw new ArgumentNullException(nameof(options));
        return this;
    }

    /// <summary>Enables heartbeat on the session. Configure this before Build.</summary>
    public KableClientBuilder<TMessage> UseHeartbeat(HeartbeatOptions<TMessage> options)
    {
        _heartbeatOptions = options ?? throw new ArgumentNullException(nameof(options));
        return this;
    }

    public IDeviceSession<TMessage> Build()
    {
        if (_factory == null)
            throw new InvalidOperationException("ConnectionFactory must be configured (e.g. UseTcp, UseSerialPort, or UseSimulator).");

        if (_codec == null)
            throw new InvalidOperationException("ProtocolCodec must be configured (e.g. UseCodec).");

        return new KableSession<TMessage>(_factory, _codec, _observer,
            heartbeatOptions: _heartbeatOptions, deviceId: _deviceId, sessionOptions: _sessionOptions)
        { DefaultRequestTimeout = _defaultRequestTimeout };
    }

    private sealed class DelegateConnectionFactory : IConnectionFactory
    {
        private readonly Func<ValueTask<IConnectionContext>> _creator;
        public DelegateConnectionFactory(Func<ValueTask<IConnectionContext>> creator) => _creator = creator;
        public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default) => _creator();
    }
}
