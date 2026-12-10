namespace Kable.Gem.Data;

using System;
using System.Collections.Generic;
using System.Globalization;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Hsms.Secs2;

/// <summary>
/// Thread-safe registry for SEMI E30 Status Variables (SVID), Data Variables (DVID), and Equipment Constants (ECID).
/// </summary>
public sealed partial class GemVariableRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<GemId, VariableEntry> _entries = [];
    private GemControlState _previousControlState;
    private GemProcessState _previousProcessState;

    public GemVariableRegistry()
        : this(new GemOptions(), stateMachine: null, clockService: null, registerStandardVariables: null, roles: null)
    {
    }

    public GemVariableRegistry(
        GemOptions? options,
        GemStateMachine? stateMachine = null,
        GemClockService? clockService = null,
        bool? registerStandardVariables = null,
        GemRoleBindingMap? roles = null)
    {
        GemOptions resolvedOptions = options ?? new GemOptions();
        Dialect = resolvedOptions.Dialect.Snapshot();
        Roles = roles ?? new GemRoleBindingMap();
        GemClockService resolvedClock = clockService ?? new GemClockService(resolvedOptions);

        if (stateMachine != null)
        {
            _previousControlState = stateMachine.ControlState;
            _previousProcessState = stateMachine.ProcessState;
            stateMachine.ControlStateChanged += (_, e) =>
            {
                lock (_sync)
                {
                    _previousControlState = e.PreviousState;
                }
            };
            stateMachine.ProcessStateChanged += (_, e) =>
            {
                lock (_sync)
                {
                    _previousProcessState = e.PreviousState;
                }
            };
        }

        if (registerStandardVariables ?? resolvedOptions.RegisterDevelopmentDefaults)
        {
            RegisterStandardDefaults(resolvedOptions, stateMachine, resolvedClock);
        }
    }

    public GemDialectOptions Dialect { get; }
    public GemRoleBindingMap Roles { get; }

    public void Register(
        GemVariableDefinition definition,
        Func<SecsItem>? valueProvider = null,
        Action<SecsItem>? onChanged = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_sync)
        {
            _entries[definition.Id] = new VariableEntry(
                definition,
                valueProvider,
                definition.DefaultValue,
                onChanged);
        }
    }

    public void RegisterSvid(GemId svid, string name, SecsItemFormat format, Func<SecsItem> valueProvider, string units = "")
    {
        ArgumentNullException.ThrowIfNull(valueProvider);
        Register(new GemVariableDefinition(svid, name, format, units, GemVariableKind.Svid), valueProvider);
    }

    public void RegisterSvid(GemId svid, string name, SecsItem initialValue, string units = "")
    {
        ArgumentNullException.ThrowIfNull(initialValue);
        Register(new GemVariableDefinition(svid, name, initialValue.Format, units, GemVariableKind.Svid, initialValue));
    }

    public void RegisterDvid(
        GemId dvid,
        string name,
        SecsItemFormat format,
        Func<SecsItem>? valueProvider = null,
        SecsItem? defaultValue = null,
        string units = "")
    {
        Register(new GemVariableDefinition(dvid, name, format, units, GemVariableKind.Dvid, defaultValue), valueProvider);
    }

    public void RegisterEcid(GemVariableDefinition definition, Action<SecsItem>? onChanged = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        GemVariableDefinition normalized = definition.Kind == GemVariableKind.Ecid
            ? definition
            : definition with { Kind = GemVariableKind.Ecid };
        Register(normalized, valueProvider: null, onChanged: onChanged);
    }

    public bool TryGetDefinition(GemId id, out GemVariableDefinition? definition)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(id, out VariableEntry? entry))
            {
                definition = entry.Definition;
                return true;
            }
        }

        definition = null;
        return false;
    }

    public bool TryGetValue(GemId id, out SecsItem? value)
    {
        Func<SecsItem>? provider = null;
        lock (_sync)
        {
            if (!_entries.TryGetValue(id, out VariableEntry? entry))
            {
                value = null;
                return false;
            }

            if (entry.ValueProvider != null)
            {
                provider = entry.ValueProvider;
            }
            else
            {
                value = entry.CurrentValue;
                return value != null;
            }
        }

        value = provider();
        return value != null;
    }

    public bool SetValue(GemId id, SecsItem value)
    {
        ArgumentNullException.ThrowIfNull(value);
        Action<SecsItem>? callback = null;
        lock (_sync)
        {
            if (!_entries.TryGetValue(id, out VariableEntry? entry))
            {
                return false;
            }

            entry.CurrentValue = value;
            callback = entry.OnChanged;
        }

        callback?.Invoke(value);
        return true;
    }

    /// <summary>
    /// Validates and atomically applies a batch of ECID updates, returning SEMI E5 EAC (0=OK, 1=Unknown, 3=OutOfRange).
    /// </summary>
    public byte TrySetEcidBatch(IReadOnlyList<(GemId Ecid, SecsItem Value)> updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        List<(VariableEntry Entry, SecsItem Value)> pending = new(updates.Count);

        lock (_sync)
        {
            for (int i = 0; i < updates.Count; i++)
            {
                (GemId ecid, SecsItem value) = updates[i];
                if (!_entries.TryGetValue(ecid, out VariableEntry? entry) || entry.Definition.Kind != GemVariableKind.Ecid)
                {
                    return 1;
                }

                if (!IsValueWithinBounds(entry.Definition, value))
                {
                    return 3;
                }

                pending.Add((entry, value));
            }

            for (int i = 0; i < pending.Count; i++)
            {
                pending[i].Entry.CurrentValue = pending[i].Value;
            }
        }

        for (int i = 0; i < pending.Count; i++)
        {
            pending[i].Entry.OnChanged?.Invoke(pending[i].Value);
        }

        return 0;
    }

    public IReadOnlyList<GemVariableDefinition> GetDefinitions(GemVariableKind? kind = null)
    {
        List<GemVariableDefinition> result = [];
        lock (_sync)
        {
            foreach (VariableEntry entry in _entries.Values)
            {
                if (!kind.HasValue || entry.Definition.Kind == kind.Value)
                {
                    result.Add(entry.Definition);
                }
            }
        }

        result.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        return result;
    }

    private sealed class VariableEntry(
        GemVariableDefinition definition,
        Func<SecsItem>? valueProvider,
        SecsItem? currentValue,
        Action<SecsItem>? onChanged)
    {
        public GemVariableDefinition Definition { get; } = definition;
        public Func<SecsItem>? ValueProvider { get; } = valueProvider;
        public SecsItem? CurrentValue { get; set; } = currentValue;
        public Action<SecsItem>? OnChanged { get; } = onChanged;
    }
}
