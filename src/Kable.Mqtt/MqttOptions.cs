namespace Kable.Mqtt;

using System;
using MQTTnet.Protocol;

public enum MqttOutboxFullMode
{
    DropOldest = 0,
    RejectNew = 1
}

public sealed class MqttOptions
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1883;
    public string ClientId { get; set; } = "KablePublisher";
    public string TopicPrefix { get; set; } = "kable/telemetry";
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool UseTls { get; set; }
    public bool AllowUntrustedCertificates { get; set; }

    public string? WillTopic { get; set; }
    public byte[]? WillPayload { get; set; }
    public MqttQualityOfServiceLevel WillQos { get; set; } = MqttQualityOfServiceLevel.AtMostOnce;
    public bool WillRetain { get; set; }

    public int OutboxCapacity { get; set; }
    public MqttOutboxFullMode OutboxFullMode { get; set; } = MqttOutboxFullMode.DropOldest;
    public bool EnableAutoReconnect { get; set; } = true;
    public TimeSpan ReconnectInitialDelay { get; set; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan ReconnectMaxDelay { get; set; } = TimeSpan.FromSeconds(30);
    public TimeProvider? TimeProvider { get; set; }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host)) ThrowArgument("MQTT Host must not be empty.", nameof(Host));
        if (Port is <= 0 or > 65535) ThrowOutOfRange(nameof(Port));
        if (OutboxCapacity < 0) ThrowOutOfRange(nameof(OutboxCapacity));
        if (!Enum.IsDefined(OutboxFullMode)) ThrowOutOfRange(nameof(OutboxFullMode));
        if (!Enum.IsDefined(WillQos)) ThrowOutOfRange(nameof(WillQos));
        if (WillTopic != null && (string.IsNullOrWhiteSpace(WillTopic) || WillTopic.IndexOfAny(['+', '#', '\0']) >= 0))
            ThrowArgument("MQTT WillTopic must not be whitespace or contain wildcards ('+', '#') or NUL characters.", nameof(WillTopic));
        if (ReconnectInitialDelay <= TimeSpan.Zero || ReconnectInitialDelay.TotalMilliseconds > int.MaxValue)
            ThrowOutOfRange(nameof(ReconnectInitialDelay));
        if (ReconnectMaxDelay < ReconnectInitialDelay || ReconnectMaxDelay.TotalMilliseconds > int.MaxValue)
            ThrowOutOfRange(nameof(ReconnectMaxDelay));
    }

    private static void ThrowArgument(string message, string paramName) => throw new ArgumentException(message, paramName);
    private static void ThrowOutOfRange(string paramName) => throw new ArgumentOutOfRangeException(paramName);
}
