namespace Kable.Mqtt;

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Mqtt.Telemetry;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

public sealed partial class MqttTelemetryPublisher
{
    internal static MqttClientOptions BuildClientOptions(MqttOptions opt)
    {
        ArgumentNullException.ThrowIfNull(opt);
        opt.Validate();

        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(opt.Host, opt.Port)
            .WithClientId(opt.ClientId)
            .WithCleanSession(true);

        if (!string.IsNullOrEmpty(opt.Username))
        {
            builder.WithCredentials(opt.Username, opt.Password);
        }

        if (opt.UseTls)
        {
            builder.WithTlsOptions(tls =>
            {
                tls.UseTls(true);
                if (opt.AllowUntrustedCertificates)
                {
                    tls.WithAllowUntrustedCertificates(true);
                    tls.WithIgnoreCertificateChainErrors(true);
                    tls.WithIgnoreCertificateRevocationErrors(true);
                    tls.WithCertificateValidationHandler(_ => true);
                }
            });
        }

        if (opt.WillTopic != null)
        {
            builder.WithWillTopic(opt.WillTopic)
                .WithWillQualityOfServiceLevel(opt.WillQos)
                .WithWillRetain(opt.WillRetain);

            if (opt.WillPayload != null)
            {
                builder.WithWillPayload(opt.WillPayload);
            }
        }

        return builder.Build();
    }

    private static async ValueTask<MqttApplicationMessage> BuildMetricMessageAsync(
        string topic,
        TelemetryMetric metric,
        MqttQualityOfServiceLevel qos)
    {
        var stream = new MemoryStream();
        await using (stream.ConfigureAwait(false))
        {
            var writer = new Utf8JsonWriter(stream);
            await using (writer.ConfigureAwait(false))
            {
                writer.WriteStartObject();
                writer.WriteString("name", metric.Name);
                writer.WriteNumber("value", metric.Value);
                writer.WriteNumber("timestamp", metric.TimestampTicks);

                if (metric.Tags != null)
                {
                    writer.WriteStartObject("tags");
                    foreach (var (k, v) in metric.Tags)
                    {
                        writer.WriteString(k, v);
                    }
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WriteNull("tags");
                }
                writer.WriteEndObject();
            }

            return new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(stream.ToArray())
                .WithQualityOfServiceLevel(qos)
                .Build();
        }
    }

    private static MqttApplicationMessage BuildRawMessage(
        string topic,
        ReadOnlyMemory<byte> payload,
        MqttQualityOfServiceLevel qos)
    {
        var builder = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithQualityOfServiceLevel(qos);

        if (MemoryMarshal.TryGetArray(payload, out ArraySegment<byte> segment))
        {
            builder.WithPayload(segment);
        }
        else
        {
            builder.WithPayload(payload.ToArray());
        }

        return builder.Build();
    }

    private async Task SendOrBufferAsync(
        MqttApplicationMessage message,
        MqttQualityOfServiceLevel qos,
        string topic,
        CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        await _sendGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (!_client.IsConnected)
            {
                if (_outbox != null)
                {
                    EnqueueOfflineMessage(message);
                    return;
                }

                HandleDisconnectedPublish(qos, topic);
                return;
            }

            if (_outbox is { Count: > 0 })
            {
                await _outbox.DrainAsync((queued, token) => _client.PublishAsync(queued, token), linked.Token)
                    .ConfigureAwait(false);
            }

            await _client.PublishAsync(message, linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && _outbox != null && !_client.IsConnected && !linked.IsCancellationRequested)
        {
            if (_logger != null) LogPublishBuffered(_logger, topic, ex);
            EnqueueOfflineMessage(message);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private void EnqueueOfflineMessage(MqttApplicationMessage message)
    {
        if (_outbox != null && !_outbox.TryEnqueue(message) && _logger != null)
        {
            LogOutboxRejected(_logger, message.Topic);
        }
    }

    private void HandleDisconnectedPublish(MqttQualityOfServiceLevel qos, string topic)
    {
        if (qos != MqttQualityOfServiceLevel.AtMostOnce)
        {
            throw new DeviceDisconnectedException($"Cannot publish MQTT message to '{topic}' with QoS {qos} while disconnected.");
        }

        Interlocked.Increment(ref _droppedWhileDisconnected);
        if (_logger != null) LogDroppedWhileDisconnected(_logger, topic);
    }

    private static void ValidatePublishTopicSegment(string segment, string paramName)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            throw new ArgumentException("MQTT publish topic segment must not be null or whitespace.", paramName);
        }

        if (segment.IndexOfAny(['+', '#', '\0']) >= 0)
        {
            throw new ArgumentException($"MQTT publish topic segment '{segment}' must not contain wildcards ('+', '#') or NUL characters.", paramName);
        }
    }
}
