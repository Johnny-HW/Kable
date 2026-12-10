namespace Kable.Modbus.Slave;

using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Kable.Builder;
using Kable.Core;
using Kable.Engine;
using Kable.Modbus.Codecs;
using Kable.Modbus.Messages;
using Kable.Transports;

/// <summary>1:N Modbus-TCP slave server backed by <see cref="KableServerBuilder{TMessage}"/> and <see cref="IModbusRegisterStore"/>.</summary>
public sealed class ModbusTcpSlave : IAsyncDisposable
{
    private readonly IKableServer<ModbusTcpMessage> _server;
    private readonly byte? _unitId;

    public IModbusRegisterStore Store { get; }
    public int Port { get; }
    public bool IsRunning => _server.IsRunning;
    public int ActiveSessionCount => _server.ActiveSessionCount;

    public ModbusTcpSlave(
        IModbusRegisterStore store,
        int port = 502,
        IPAddress? listenAddress = null,
        byte? unitId = null,
        Action<KableServerOptions>? configureServer = null)
        : this(
            store ?? throw new ArgumentNullException(nameof(store)),
            listenAddress ?? IPAddress.Any,
            port,
            unitId,
            configureServer)
    {
    }

    private ModbusTcpSlave(
        IModbusRegisterStore store,
        IPAddress listenAddress,
        int port,
        byte? unitId,
        Action<KableServerOptions>? configureServer)
    {
        Store = store;
        _unitId = unitId;

        var options = new KableServerOptions();
        configureServer?.Invoke(options);

        var tcpListener = new TcpConnectionListener(listenAddress, port);
        _server = new KableServer<ModbusTcpMessage>(tcpListener, () => new ModbusTcpCodec(), options);
        Port = tcpListener.LocalEndPoint is IPEndPoint ep ? ep.Port : 0;
        _server.MessageReceived += OnMessageReceived;
    }

    public ModbusTcpSlave(
        IModbusRegisterStore store,
        IConnectionListener listener,
        byte? unitId = null,
        Action<KableServerOptions>? configureServer = null)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentNullException.ThrowIfNull(listener);
        _unitId = unitId;

        Port = listener is TcpConnectionListener tcpListener && tcpListener.LocalEndPoint is IPEndPoint ep
            ? ep.Port
            : 0;

        var builder = new KableServerBuilder<ModbusTcpMessage>()
            .WithListener(listener)
            .UseCodec(() => new ModbusTcpCodec());

        if (configureServer != null)
        {
            builder.ConfigureOptions(configureServer);
        }

        _server = builder.Build();
        _server.MessageReceived += OnMessageReceived;
    }

    public Task StartAsync(CancellationToken ct = default) => _server.StartAsync(ct);

    public Task StopAsync(TimeSpan timeout = default, CancellationToken ct = default) => _server.StopAsync(timeout, ct);

    public ValueTask DisposeAsync()
    {
        _server.MessageReceived -= OnMessageReceived;
        return _server.DisposeAsync();
    }

    private void OnMessageReceived(object? sender, ServerMessageReceivedEventArgs<ModbusTcpMessage> e)
    {
        ModbusTcpMessage request = e.Message;
        if (_unitId is { } expectedUnit && request.UnitId != expectedUnit)
        {
            return;
        }

        ModbusTcpMessage response = ModbusSlaveRequestHandler.Process(Store, request);
        ValueTask send = e.Session.SendAsync(response);
        if (!send.IsCompletedSuccessfully)
        {
            _ = ObserveSendAsync(send.AsTask());
        }
    }

    private static async Task ObserveSendAsync(Task sendTask)
    {
        try
        {
            await sendTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            Trace.TraceInformation("ModbusTcpSlave reply dropped after session shutdown: {0}", ex.Message);
        }
    }
}
