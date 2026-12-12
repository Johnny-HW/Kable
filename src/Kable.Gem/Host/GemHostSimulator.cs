namespace Kable.Gem.Host;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// High-level SEMI E30 GEM Host client wrapping <see cref="IHsmsClient"/> with typed SECS-II helpers and inbound event decoding.
/// </summary>
public sealed partial class GemHostSimulator : IAsyncDisposable
{
    private readonly IHsmsClient _client;
    private readonly bool _ownsClient;
    private readonly ILogger<GemHostSimulator>? _logger;
    private readonly ConcurrentQueue<GemHostDiscreteVariableData> _receivedDiscreteData = new();
    private readonly ConcurrentQueue<GemHostFormattedVariableData> _receivedFormattedData = new();
    private int _disposed;

    public IHsmsClient Client => _client;
    public bool IsConnected => _client.IsConnected;
    public bool IsSelected => _client.IsSelected;
    public ushort SessionId => _client.SessionId;
    public bool AutoReplyAutonomousMessages { get; set; } = true;
    public GemDialectOptions Dialect { get; set; } = new();
    public IReadOnlyList<GemHostDiscreteVariableData> ReceivedDiscreteData => _receivedDiscreteData.ToArray();
    public IReadOnlyList<GemHostFormattedVariableData> ReceivedFormattedData => _receivedFormattedData.ToArray();

    public event EventHandler<GemHostEventReport>? EventReportReceived;
    public event EventHandler<GemHostAnnotatedEventReport>? AnnotatedEventReportReceived;
    public event EventHandler<GemHostDiscreteVariableData>? DiscreteDataReceived;
    public event EventHandler<GemHostFormattedVariableData>? FormattedDataReceived;
    public event EventHandler<GemHostTraceData>? TraceDataReceived;
    public event EventHandler<GemHostAlarmReport>? AlarmReportReceived;
    public event EventHandler<GemHostTerminalRequest>? TerminalRequestReceived;
    public event EventHandler<GemHostS9Error>? S9ErrorReceived;
    public event EventHandler<GemHostEstablishCommEventArgs>? EstablishCommReceived;

    public GemHostSimulator(HsmsOptions options, ILogger<HsmsClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _client = new HsmsClient(options, logger);
        _ownsClient = true;
        _client.PrimaryMessageReceived += OnClientPrimaryMessageReceived;
    }

    public GemHostSimulator(IHsmsClient client, bool ownsClient = false, ILogger<GemHostSimulator>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _ownsClient = ownsClient;
        _logger = logger;
        _client.PrimaryMessageReceived += OnClientPrimaryMessageReceived;
    }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _client.ConnectAsync(ct);
    }

    public Task DisconnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _client.DisconnectAsync(ct);
    }

    public Task LinktestAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _client.LinktestAsync(ct);
    }

    public Task<HsmsMessage?> SendRawAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _client.SendPrimaryAsync(stream, function, body, replyExpected, ct);
    }

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Disposes client only when owned by this host simulator.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _client.PrimaryMessageReceived -= OnClientPrimaryMessageReceived;
        if (_ownsClient)
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnClientPrimaryMessageReceived(object? sender, HsmsMessage message)
        => _ = HandleInboundPrimaryAsync(message);

    private async Task HandleInboundPrimaryAsync(HsmsMessage message)
    {
        try
        {
            var header = message.Header;
            switch ((header.Stream, header.Function))
            {
                case (1, 1):
                    await ReplyIfAutoAsync(message, SecsItem.L()).ConfigureAwait(false);
                    break;

                case (1, 13):
                    HandleEstablishComm(message);
                    await ReplyIfAutoAsync(message, SecsItem.L(SecsItem.B(0x00), SecsItem.L())).ConfigureAwait(false);
                    break;

                case (5, 1):
                    HandleAlarmReport(message);
                    await ReplyIfAutoAsync(message, SecsItem.B(0x00)).ConfigureAwait(false);
                    break;

                case (6, 1):
                    HandleTraceData(message);
                    await ReplyIfAutoAsync(message, SecsItem.B(0x00)).ConfigureAwait(false);
                    break;

                case (6, 3):
                    HandleDiscreteVariableData(message);
                    await ReplyIfAutoAsync(message, SecsItem.B(0x00)).ConfigureAwait(false);
                    break;

                case (6, 9):
                    HandleFormattedVariableData(message);
                    await ReplyIfAutoAsync(message, SecsItem.B(0x00)).ConfigureAwait(false);
                    break;

                case (6, 11):
                    HandleEventReport(message);
                    await ReplyIfAutoAsync(message, SecsItem.B(0x00)).ConfigureAwait(false);
                    break;

                case (6, 13):
                    HandleAnnotatedEventReport(message);
                    await ReplyIfAutoAsync(message, SecsItem.B(0x00)).ConfigureAwait(false);
                    break;

                case (7, 1):
                    await ReplyIfAutoAsync(message, HandleEquipmentS7F1(message)).ConfigureAwait(false);
                    break;

                case (7, 3):
                    await ReplyIfAutoAsync(message, HandleEquipmentS7F3(message)).ConfigureAwait(false);
                    break;

                case (7, 5):
                    await ReplyIfAutoAsync(message, HandleEquipmentS7F5(message)).ConfigureAwait(false);
                    break;

                case (10, 1):
                    HandleTerminalRequest(message);
                    await ReplyIfAutoAsync(message, SecsItem.B(0x00)).ConfigureAwait(false);
                    break;

                case (9, _):
                    HandleS9Error(message);
                    break;
            }
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or ObjectDisposedException or OperationCanceledException)
        {
            if (_logger is not null)
            {
                LogInboundTransportClosed(_logger, ex, message);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogInboundHandlerFailed(_logger, ex, message);
            }
        }
    }

    private Task ReplyIfAutoAsync(HsmsMessage primary, SecsItem? body)
    {
        if (!AutoReplyAutonomousMessages || !primary.Header.WBit || Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        return _client.ReplyAsync(primary, body, CancellationToken.None);
    }

    private void HandleEstablishComm(HsmsMessage message)
    {
        var body = message.DecodeBody();
        string mdln = body is { Format: SecsItemFormat.List, Count: >= 1 } ? body[0].GetString() : string.Empty;
        string softRev = body is { Format: SecsItemFormat.List, Count: >= 2 } ? body[1].GetString() : string.Empty;
        EstablishCommReceived?.Invoke(this, new GemHostEstablishCommEventArgs(mdln, softRev, message));
    }

    private void HandleAlarmReport(HsmsMessage message)
    {
        var body = RequireList(message.DecodeBody(), 3, "S5F1");
        byte alcd = ReadByte(body[0]);
        GemId alid = GemIdCodec.Decode(body[1], "S5F1 ALID");
        string text = body[2].GetString();
        AlarmReportReceived?.Invoke(this, new GemHostAlarmReport(alcd, (alcd & 0x80) != 0, alid, text, message));
    }

    private void HandleEventReport(HsmsMessage message)
    {
        var body = RequireList(message.DecodeBody(), 3, "S6F11");
        uint dataId = ReadUInt32(body[0]);
        GemId ceid = GemIdCodec.Decode(body[1], "S6F11 CEID");
        var reportItems = RequireList(body[2], 0, "S6F11.Reports").Items;
        var reports = new GemHostReportData[reportItems.Count];
        for (int i = 0; i < reportItems.Count; i++)
        {
            var entry = RequireList(reportItems[i], 2, "S6F11.ReportEntry");
            GemId rptid = GemIdCodec.Decode(entry[0], "S6F11 RPTID");
            var values = RequireList(entry[1], 0, "S6F11.ReportValues").Items;
            reports[i] = new GemHostReportData(rptid, values);
        }

        EventReportReceived?.Invoke(this, new GemHostEventReport(dataId, ceid, reports, message));
    }

    private void HandleTraceData(HsmsMessage message)
        => TraceDataReceived?.Invoke(this, ParseTraceData(message));

    private void HandleAnnotatedEventReport(HsmsMessage message)
        => AnnotatedEventReportReceived?.Invoke(this, ParseAnnotatedEventReport(message, "S6F13"));

    private void HandleTerminalRequest(HsmsMessage message)
    {
        var body = RequireList(message.DecodeBody(), 2, "S10F1");
        byte tid = ReadByte(body[0]);
        string text = body[1].GetString();
        TerminalRequestReceived?.Invoke(this, new GemHostTerminalRequest(tid, text, message));
    }

    private void HandleS9Error(HsmsMessage message)
    {
        var body = message.DecodeBody();
        ReadOnlyMemory<byte> raw = body is { Format: SecsItemFormat.Binary or SecsItemFormat.U1 }
            ? body.GetMemory()
            : ReadOnlyMemory<byte>.Empty;
        HsmsHeader? offending = raw.Length >= HsmsHeader.HeaderSize
            ? HsmsHeader.ReadFrom(raw.Span)
            : null;
        S9ErrorReceived?.Invoke(this, new GemHostS9Error(message.Header.Function, offending, raw, message));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "GEM host inbound handler stopped because transport closed for {Message}.")]
    private static partial void LogInboundTransportClosed(ILogger logger, Exception ex, HsmsMessage message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unhandled error processing GEM host inbound message {Message}.")]
    private static partial void LogInboundHandlerFailed(ILogger logger, Exception ex, HsmsMessage message);
}
