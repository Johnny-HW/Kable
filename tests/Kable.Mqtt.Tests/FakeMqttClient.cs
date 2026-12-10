namespace Kable.Mqtt.Tests;

using System.Collections.Concurrent;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Diagnostics;

internal sealed class FakeMqttClient : IMqttClient
{
    public bool IsConnected { get; set; }
    public MqttClientOptions? Options { get; private set; }
    public ConcurrentQueue<MqttApplicationMessage> PublishedMessages { get; } = new();
    public int ConnectCalls { get; private set; }
    public bool Disposed { get; private set; }

    public Func<MqttClientOptions, CancellationToken, Task<MqttClientConnectResult>>? OnConnectAsync { get; set; }
    public Func<MqttApplicationMessage, CancellationToken, Task<MqttClientPublishResult>>? OnPublishAsync { get; set; }

    public event Func<MqttApplicationMessageReceivedEventArgs, Task>? ApplicationMessageReceivedAsync;
    public event Func<MqttClientConnectedEventArgs, Task>? ConnectedAsync;
    public event Func<MqttClientConnectingEventArgs, Task>? ConnectingAsync;
    public event Func<MqttClientDisconnectedEventArgs, Task>? DisconnectedAsync;
    public event Func<InspectMqttPacketEventArgs, Task>? InspectPacketAsync;

    public async Task<MqttClientConnectResult> ConnectAsync(MqttClientOptions options, CancellationToken cancellationToken = default)
    {
        ConnectCalls++;
        Options = options;
        var result = OnConnectAsync != null
            ? await OnConnectAsync(options, cancellationToken)
            : new MqttClientConnectResult();
        IsConnected = true;
        var handler = ConnectedAsync;
        if (handler != null)
        {
            await handler(new MqttClientConnectedEventArgs(result));
        }

        return result;
    }

    public async Task DisconnectAsync(MqttClientDisconnectOptions options, CancellationToken cancellationToken = default)
    {
        bool wasConnected = IsConnected;
        IsConnected = false;
        var handler = DisconnectedAsync;
        if (handler != null)
        {
            await handler(new MqttClientDisconnectedEventArgs(
                wasConnected,
                new MqttClientConnectResult(),
                MqttClientDisconnectReason.NormalDisconnection,
                null,
                null,
                null));
        }
    }

    public async Task SimulateDropAsync()
    {
        bool wasConnected = IsConnected;
        IsConnected = false;
        var handler = DisconnectedAsync;
        if (handler != null)
        {
            await handler(new MqttClientDisconnectedEventArgs(
                wasConnected,
                new MqttClientConnectResult(),
                MqttClientDisconnectReason.UnspecifiedError,
                "simulated drop",
                null,
                new IOException("simulated drop")));
        }
    }

    public async Task<MqttClientPublishResult> PublishAsync(MqttApplicationMessage applicationMessage, CancellationToken cancellationToken = default)
    {
        if (OnPublishAsync != null)
        {
            return await OnPublishAsync(applicationMessage, cancellationToken);
        }

        PublishedMessages.Enqueue(applicationMessage);
        return new MqttClientPublishResult(1, MqttClientPublishReasonCode.Success, null, Array.Empty<MQTTnet.Packets.MqttUserProperty>());
    }

    public Task PingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SendExtendedAuthenticationExchangeDataAsync(MqttExtendedAuthenticationExchangeData data, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<MqttClientSubscribeResult> SubscribeAsync(MqttClientSubscribeOptions options, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<MqttClientUnsubscribeResult> UnsubscribeAsync(MqttClientUnsubscribeOptions options, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public void Dispose()
    {
        Disposed = true;
        _ = ApplicationMessageReceivedAsync;
        _ = ConnectingAsync;
        _ = InspectPacketAsync;
    }
}
