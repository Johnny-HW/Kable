namespace Kable.Eda;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Eda.E125;
using Kable.Eda.E134;
using Kable.Gem;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Bridges live <see cref="IGemEngine"/> variables, collection events, and alarms into active E134 Data Collection Plans.
/// </summary>
public sealed class EdaGemBridge : IDisposable
{
    private readonly IGemEngine _engine;
    private readonly E134DataCollectionManager _dataCollection;
    private readonly EdaOutboundNotifier? _notifier;
    private readonly AsyncLocal<int> _directPublishDepth = new();
    private int _disposed;

    public EdaGemBridge(IGemEngine engine, E134DataCollectionManager dataCollection)
        : this(engine, dataCollection, notifier: null)
    {
    }

    internal EdaGemBridge(IGemEngine engine, E134DataCollectionManager dataCollection, EdaOutboundNotifier? notifier)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _dataCollection = dataCollection ?? throw new ArgumentNullException(nameof(dataCollection));
        _notifier = notifier;
        _dataCollection.SetParameterSampler(TrySampleParameter);
        if (_notifier is not null)
        {
            _notifier.OutboundPrimarySent += OnOutboundPrimarySentAsync;
        }
    }

    public E134ParameterSample? TrySampleParameter(string parameterId)
    {
        if (string.IsNullOrWhiteSpace(parameterId))
        {
            return null;
        }

        if (EdaGemMessageDecoder.TryResolveVariableId(_engine, parameterId, out GemId id) &&
            _engine.Variables.TryGetValue(id, out SecsItem? value) &&
            value is not null)
        {
            return new E134ParameterSample(
                parameterId,
                E125ProjectionHelpers.FormatSecsItem(value),
                value.Format.ToString());
        }

        return new E134ParameterSample(parameterId, null);
    }

    public async Task<bool> TriggerEventAsync(
        GemId ceid,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _directPublishDepth.Value++;
        try
        {
            bool sent = await _engine.TriggerEventAsync(ceid, dvidOverrides, ct).ConfigureAwait(false);
            await NotifyEventAsync(ceid, dvidOverrides, ct).ConfigureAwait(false);
            return sent;
        }
        finally
        {
            _directPublishDepth.Value--;
        }
    }

    public async Task<bool> SetAlarmAsync(GemId alid, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _directPublishDepth.Value++;
        try
        {
            bool changed = await _engine.SetAlarmAsync(alid, ct).ConfigureAwait(false);
            if (changed)
            {
                await NotifyAlarmAsync(alid, isSet: true, ct).ConfigureAwait(false);
            }

            return changed;
        }
        finally
        {
            _directPublishDepth.Value--;
        }
    }

    public async Task<bool> ClearAlarmAsync(GemId alid, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _directPublishDepth.Value++;
        try
        {
            bool changed = await _engine.ClearAlarmAsync(alid, ct).ConfigureAwait(false);
            if (changed)
            {
                await NotifyAlarmAsync(alid, isSet: false, ct).ConfigureAwait(false);
            }

            return changed;
        }
        finally
        {
            _directPublishDepth.Value--;
        }
    }

    public Task NotifyEventAsync(
        GemId ceid,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        Dictionary<string, E134ParameterSample> samples = EdaGemMessageDecoder.BuildEventSampleMap(_engine, ceid, dvidOverrides);
        return _dataCollection.PublishEventAsync(ceid.ToString(), samples, ct);
    }

    public Task NotifyAlarmAsync(GemId alid, bool isSet, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        (int severity, string message) = EdaGemMessageDecoder.ResolveAlarmMetadata(_engine, alid);
        return _dataCollection.PublishExceptionAsync(alid.ToString(), message, severity, isSet, ct);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _notifier is not null)
        {
            _notifier.OutboundPrimarySent -= OnOutboundPrimarySentAsync;
        }
    }

    private Task OnOutboundPrimarySentAsync(byte stream, byte function, SecsItem? body, CancellationToken ct)
    {
        if (_directPublishDepth.Value > 0 || body is null)
        {
            return Task.CompletedTask;
        }

        if (stream == 6 && function == 11 && body.Format == SecsItemFormat.List && body.Count >= 3)
        {
            if (GemIdCodec.TryDecode(body[1], out GemId ceid))
            {
                Dictionary<GemId, SecsItem>? decodedOverrides = EdaGemMessageDecoder.DecodeS6F11Variables(_engine, body[2]);
                return NotifyEventAsync(ceid, decodedOverrides, ct);
            }
        }
        else if (stream == 5 && function == 1 && body.Format == SecsItemFormat.List && body.Count >= 3)
        {
            if (body[0].Format is SecsItemFormat.Binary or SecsItemFormat.U1 &&
                body[0].Count >= 1 &&
                GemIdCodec.TryDecode(body[1], out GemId alid))
            {
                byte alcd = body[0].GetBytes()[0];
                bool isSet = (alcd & 0x80) != 0;
                int severity = alcd & 0x7F;
                string message = body[2].Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8
                    ? body[2].GetString()
                    : alid.ToString();
                return _dataCollection.PublishExceptionAsync(alid.ToString(), message, severity, isSet, ct);
            }
        }

        return Task.CompletedTask;
    }
}
