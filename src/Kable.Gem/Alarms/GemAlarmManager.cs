namespace Kable.Gem.Alarms;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Dialects;
using Kable.Gem.Events;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Manages SEMI E30 alarm definitions, set/clear state tracking, and S5F1 report generation.
/// </summary>
public sealed partial class GemAlarmManager
{
    private readonly object _sync = new();
    private readonly GemDialectOptions _dialect;
    private readonly Dictionary<GemId, AlarmEntry> _alarms = [];

    public GemAlarmManager(GemDialectOptions? dialect = null)
    {
        _dialect = dialect ?? new GemDialectOptions();
    }

    public void RegisterAlarm(GemAlarmDefinition definition, bool enabledByDefault = true)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_sync)
        {
            _alarms[definition.Id] = new AlarmEntry(definition, enabledByDefault);
        }
    }

    public bool IsAlarmSet(GemId alid)
    {
        lock (_sync)
        {
            GemId resolved = ResolveAlarmLocked(alid);
            return _alarms.TryGetValue(resolved, out AlarmEntry? entry) && entry.IsSet;
        }
    }

    public bool IsAlarmEnabled(GemId alid)
    {
        lock (_sync)
        {
            GemId resolved = ResolveAlarmLocked(alid);
            return _alarms.TryGetValue(resolved, out AlarmEntry? entry) && entry.Enabled;
        }
    }

    public IReadOnlyList<GemId> GetSetAlarmIds() => CollectMatchingIds(static entry => entry.IsSet);

    public IReadOnlyList<GemId> GetEnabledAlarmIds() => CollectMatchingIds(static entry => entry.Enabled);

    public bool SetAlarm(GemId alid) => TryTransitionAlarm(alid, targetSet: true, out _, out _);

    public bool ClearAlarm(GemId alid) => TryTransitionAlarm(alid, targetSet: false, out _, out _);

    public Task<bool> SetAlarmAsync(
        GemId alid,
        IGemTransport transport,
        GemEventManager? eventManager = null,
        CancellationToken ct = default)
        => TransitionAndPublishAsync(alid, targetSet: true, transport, eventManager, ct);

    public Task<bool> ClearAlarmAsync(
        GemId alid,
        IGemTransport transport,
        GemEventManager? eventManager = null,
        CancellationToken ct = default)
        => TransitionAndPublishAsync(alid, targetSet: false, transport, eventManager, ct);

    /// <summary>Builds an S5F1 body: &lt;L,3 &lt;B ALCD&gt; &lt;ALID&gt; &lt;A ALTX&gt;&gt;.</summary>
    public SecsItem BuildS5F1Body(GemId alid, bool isSet)
    {
        GemAlarmDefinition def;
        lock (_sync)
        {
            GemId resolved = ResolveAlarmLocked(alid);
            if (!_alarms.TryGetValue(resolved, out AlarmEntry? entry))
            {
                throw new KeyNotFoundException($"Alarm {alid} is not registered.");
            }

            def = entry.Definition;
        }

        return BuildS5F1Body(def, isSet, _dialect.IdFormat);
    }

    private async Task<bool> TransitionAndPublishAsync(
        GemId alid,
        bool targetSet,
        IGemTransport transport,
        GemEventManager? eventManager,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (!TryTransitionAlarm(alid, targetSet, out GemAlarmDefinition def, out bool isEnabled))
        {
            return false;
        }

        if (isEnabled)
        {
            SecsItem body = BuildS5F1Body(def, targetSet, _dialect.IdFormat);
            await transport.SendPrimaryAsync(stream: 5, function: 1, body, replyExpected: true, ct).ConfigureAwait(false);
        }

        GemId? ceid = targetSet ? def.SetEventId : def.ClearEventId;
        if (eventManager != null && ceid.HasValue)
        {
            await eventManager.TriggerEventAsync(ceid.Value, transport, ct: ct).ConfigureAwait(false);
        }

        return true;
    }

    internal bool TryTransitionAlarm(
        GemId alid,
        bool targetSet,
        out GemAlarmDefinition def,
        out bool isEnabled)
    {
        lock (_sync)
        {
            GemId resolved = ResolveAlarmLocked(alid);
            if (!_alarms.TryGetValue(resolved, out AlarmEntry? entry))
            {
                throw new KeyNotFoundException($"Alarm {alid} is not registered.");
            }

            def = entry.Definition;
            isEnabled = entry.Enabled;
            bool changed = entry.IsSet != targetSet;
            entry.IsSet = targetSet;
            return changed;
        }
    }

    private GemId ResolveAlarmLocked(GemId alid)
        => GemIdCodec.Resolve(alid, _dialect.IdFormat, id => _alarms.ContainsKey(id));

    private List<GemId> CollectMatchingIds(Func<AlarmEntry, bool> predicate)
    {
        List<GemId> ids = [];
        lock (_sync)
        {
            foreach (KeyValuePair<GemId, AlarmEntry> kvp in _alarms)
            {
                if (predicate(kvp.Value))
                {
                    ids.Add(kvp.Key);
                }
            }
        }

        ids.Sort();
        return ids;
    }

    internal static SecsItem BuildS5F1Body(GemAlarmDefinition def, bool isSet, GemIdFormat idFormat = GemIdFormat.U4)
    {
        byte alcd = (byte)((isSet ? 0x80 : 0x00) | (def.Code & 0x7F));
        return SecsItem.L(SecsItem.B(alcd), GemIdCodec.Encode(def.Id, idFormat), SecsItem.A(def.Text));
    }

    private sealed class AlarmEntry(GemAlarmDefinition definition, bool enabled)
    {
        public GemAlarmDefinition Definition { get; } = definition;
        public bool Enabled { get; set; } = enabled;
        public bool IsSet { get; set; }
    }
}
