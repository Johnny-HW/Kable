namespace Kable.Gem.Limits;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Manages SEMI E30 variable limit monitoring (S2F45-S2F48) and deadband zone-crossing evaluation.
/// </summary>
public sealed partial class GemLimitsManager
{
    private readonly object _sync = new();
    private readonly Dictionary<(GemId Vid, byte LimitId), LimitEntry> _limits = [];
    private readonly Func<GemId, bool>? _isValidVariableId;
    private readonly GemDialectOptions _dialect;
    private readonly double _defaultHysteresisDeadband;

    public GemLimitsManager()
        : this(isValidVariableId: null, defaultHysteresisDeadband: 0.0, dialect: null)
    {
    }

    public GemLimitsManager(double defaultHysteresisDeadband)
        : this(isValidVariableId: null, defaultHysteresisDeadband, dialect: null)
    {
    }

    public GemLimitsManager(
        Func<GemId, bool>? isValidVariableId = null,
        double defaultHysteresisDeadband = 0.0,
        GemDialectOptions? dialect = null)
    {
        if (double.IsNaN(defaultHysteresisDeadband) || defaultHysteresisDeadband < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(defaultHysteresisDeadband),
                "Hysteresis deadband must be a non-negative finite number.");
        }

        _isValidVariableId = isValidVariableId;
        _defaultHysteresisDeadband = defaultHysteresisDeadband;
        _dialect = dialect ?? new GemDialectOptions();
    }

    public event EventHandler<GemLimitTransition>? LimitTransitioned;

    public void DefineLimit(GemLimitDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        double? upper = ExtractOptionalDouble(definition.UpperDeadband, nameof(definition.UpperDeadband));
        double? lower = ExtractOptionalDouble(definition.LowerDeadband, nameof(definition.LowerDeadband));

        if (upper.HasValue && lower.HasValue && upper.Value < lower.Value)
        {
            throw new ArgumentException("UpperDeadband cannot be less than LowerDeadband.", nameof(definition));
        }

        lock (_sync)
        {
            _limits[(definition.VariableId, definition.LimitId)] =
                new LimitEntry(definition, upper, lower, GemLimitZone.Undefined);
        }
    }

    public bool RemoveLimit(GemId variableId, byte limitId)
    {
        lock (_sync)
        {
            return _limits.Remove((variableId, limitId));
        }
    }

    public void ClearLimits(GemId variableId)
    {
        lock (_sync)
        {
            ClearVariableLocked(variableId);
        }
    }

    public void ClearAllLimits()
    {
        lock (_sync)
        {
            _limits.Clear();
        }
    }

    public IReadOnlyList<GemLimitDefinition> GetLimits(GemId variableId)
    {
        lock (_sync)
        {
            return _limits.Values
                .Where(e => e.Definition.VariableId == variableId)
                .OrderBy(static e => e.Definition.LimitId)
                .Select(static e => e.Definition)
                .ToArray();
        }
    }

    public IReadOnlyList<GemLimitDefinition> GetAllLimits()
    {
        lock (_sync)
        {
            return _limits.Values
                .OrderBy(static e => e.Definition.VariableId)
                .ThenBy(static e => e.Definition.LimitId)
                .Select(static e => e.Definition)
                .ToArray();
        }
    }

    public IReadOnlyList<GemLimitTransition> Evaluate(GemId vid, double value)
    {
        if (double.IsNaN(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Evaluated value cannot be NaN.");
        }

        List<GemLimitTransition>? transitions = null;

        lock (_sync)
        {
            foreach (KeyValuePair<(GemId Vid, byte LimitId), LimitEntry> kvp in _limits)
            {
                if (kvp.Key.Vid != vid)
                {
                    continue;
                }

                LimitEntry entry = kvp.Value;
                if (!entry.Definition.Enabled || (!entry.Upper.HasValue && !entry.Lower.HasValue))
                {
                    continue;
                }

                GemLimitZone next = ComputeNextZone(
                    entry.Zone,
                    value,
                    entry.Upper,
                    entry.Lower,
                    _defaultHysteresisDeadband);

                if (next != entry.Zone)
                {
                    var transition = new GemLimitTransition(
                        vid,
                        entry.Definition.LimitId,
                        entry.Zone,
                        next,
                        SecsItem.F8(value));
                    entry.Zone = next;
                    transitions ??= [];
                    transitions.Add(transition);
                }
            }
        }

        if (transitions is null)
        {
            return Array.Empty<GemLimitTransition>();
        }

        foreach (GemLimitTransition transition in transitions)
        {
            LimitTransitioned?.Invoke(this, transition);
        }

        return transitions;
    }

    public Task<SecsItem?> HandleMessageAsync(HsmsMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();

        if (message.Header.Stream != 2)
        {
            throw new NotSupportedException($"GemLimitsManager only handles Stream 2 messages, received S{message.Header.Stream}F{message.Header.Function}.");
        }

        SecsItem? body;
        try
        {
            body = message.DecodeBody();
        }
        catch (ProtocolViolationException ex)
        {
            throw new FormatException("Malformed SECS-II body in Stream 2 limits message.", ex);
        }

        return message.Header.Function switch
        {
            45 => Task.FromResult<SecsItem?>(HandleS2F45Core(body)),
            47 => Task.FromResult<SecsItem?>(HandleS2F47Core(body)),
            _ => throw new NotSupportedException($"Unsupported Stream 2 limits function: S2F{message.Header.Function}.")
        };
    }

    private void ClearVariableLocked(GemId variableId)
    {
        var keysToRemove = new List<(GemId Vid, byte LimitId)>();
        foreach ((GemId Vid, byte LimitId) key in _limits.Keys)
        {
            if (key.Vid == variableId)
            {
                keysToRemove.Add(key);
            }
        }

        foreach ((GemId Vid, byte LimitId) key in keysToRemove)
        {
            _limits.Remove(key);
        }
    }

    private static GemLimitZone ComputeNextZone(
        GemLimitZone current,
        double value,
        double? upper,
        double? lower,
        double deadband)
    {
        if (current == GemLimitZone.AboveUpper)
        {
            if (lower.HasValue && value < lower.Value)
            {
                return GemLimitZone.BelowLower;
            }

            if (upper.HasValue && value <= upper.Value - deadband)
            {
                return GemLimitZone.InLimits;
            }

            return GemLimitZone.AboveUpper;
        }

        if (current == GemLimitZone.BelowLower)
        {
            if (upper.HasValue && value > upper.Value)
            {
                return GemLimitZone.AboveUpper;
            }

            if (lower.HasValue && value >= lower.Value + deadband)
            {
                return GemLimitZone.InLimits;
            }

            return GemLimitZone.BelowLower;
        }

        if (upper.HasValue && value > upper.Value)
        {
            return GemLimitZone.AboveUpper;
        }

        if (lower.HasValue && value < lower.Value)
        {
            return GemLimitZone.BelowLower;
        }

        return GemLimitZone.InLimits;
    }

    private sealed class LimitEntry(
        GemLimitDefinition definition,
        double? upper,
        double? lower,
        GemLimitZone zone)
    {
        public GemLimitDefinition Definition { get; } = definition;
        public double? Upper { get; } = upper;
        public double? Lower { get; } = lower;
        public GemLimitZone Zone { get; set; } = zone;
    }
}
