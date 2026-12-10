namespace Kable.Gem.Alarms;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Events;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Manages SEMI E30 alarm definitions, set/clear state tracking, and S5F1 report generation.
/// </summary>
public sealed partial class GemAlarmManager
{
    private readonly object _sync = new();
    private readonly Dictionary<uint, AlarmEntry> _alarms = [];

    public void RegisterAlarm(GemAlarmDefinition definition, bool enabledByDefault = true)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_sync)
        {
            _alarms[definition.Id] = new AlarmEntry(definition, enabledByDefault);
        }
    }

    public bool IsAlarmSet(uint alid)
    {
        lock (_sync)
        {
            return _alarms.TryGetValue(alid, out AlarmEntry? entry) && entry.IsSet;
        }
    }

    public bool IsAlarmEnabled(uint alid)
    {
        lock (_sync)
        {
            return _alarms.TryGetValue(alid, out AlarmEntry? entry) && entry.Enabled;
        }
    }

    public IReadOnlyList<uint> GetSetAlarmIds() => CollectMatchingIds(static entry => entry.IsSet);

    public IReadOnlyList<uint> GetEnabledAlarmIds() => CollectMatchingIds(static entry => entry.Enabled);

    public bool SetAlarm(uint alid) => TryTransitionAlarm(alid, targetSet: true, out _, out _);

    public bool ClearAlarm(uint alid) => TryTransitionAlarm(alid, targetSet: false, out _, out _);

    public Task<bool> SetAlarmAsync(
        uint alid,
        IGemTransport transport,
        GemEventManager? eventManager = null,
        CancellationToken ct = default)
        => TransitionAndPublishAsync(alid, targetSet: true, transport, eventManager, ct);

    public Task<bool> ClearAlarmAsync(
        uint alid,
        IGemTransport transport,
        GemEventManager? eventManager = null,
        CancellationToken ct = default)
        => TransitionAndPublishAsync(alid, targetSet: false, transport, eventManager, ct);

    /// <summary>Builds an S5F1 body: &lt;L,3 &lt;B ALCD&gt; &lt;U4 ALID&gt; &lt;A ALTX&gt;&gt;.</summary>
    public SecsItem BuildS5F1Body(uint alid, bool isSet)
    {
        GemAlarmDefinition def;
        lock (_sync)
        {
            if (!_alarms.TryGetValue(alid, out AlarmEntry? entry))
            {
                throw new KeyNotFoundException($"Alarm {alid} is not registered.");
            }

            def = entry.Definition;
        }

        return BuildS5F1Body(def, isSet);
    }

    private async Task<bool> TransitionAndPublishAsync(
        uint alid,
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
            SecsItem body = BuildS5F1Body(def, targetSet);
            await transport.SendPrimaryAsync(stream: 5, function: 1, body, replyExpected: true, ct).ConfigureAwait(false);
        }

        uint? ceid = targetSet ? def.SetEventId : def.ClearEventId;
        if (eventManager != null && ceid.HasValue)
        {
            await eventManager.TriggerEventAsync(ceid.Value, transport, ct: ct).ConfigureAwait(false);
        }

        return true;
    }

    internal bool TryTransitionAlarm(
        uint alid,
        bool targetSet,
        out GemAlarmDefinition def,
        out bool isEnabled)
    {
        lock (_sync)
        {
            if (!_alarms.TryGetValue(alid, out AlarmEntry? entry))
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

    private List<uint> CollectMatchingIds(Func<AlarmEntry, bool> predicate)
    {
        List<uint> ids = [];
        lock (_sync)
        {
            foreach (KeyValuePair<uint, AlarmEntry> kvp in _alarms)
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

    internal static SecsItem BuildS5F1Body(GemAlarmDefinition def, bool isSet)
    {
        byte alcd = (byte)((isSet ? 0x80 : 0x00) | (def.Code & 0x7F));
        return SecsItem.L(SecsItem.B(alcd), SecsItem.U4(def.Id), SecsItem.A(def.Text));
    }

    private sealed class AlarmEntry(GemAlarmDefinition definition, bool enabled)
    {
        public GemAlarmDefinition Definition { get; } = definition;
        public bool Enabled { get; set; } = enabled;
        public bool IsSet { get; set; }
    }
}
