namespace Kable.Gem.Data;

using System;
using System.Collections.Generic;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Handles SEMI E30 variable and equipment constant SECS-II requests (S1F3, S1F11, S1F21, S2F13, S2F15, S2F29).
/// </summary>
public sealed class GemVariableHandlers
{
    private readonly GemVariableRegistry _registry;
    private readonly GemDialectOptions _dialect;

    public GemVariableHandlers(GemVariableRegistry registry, GemDialectOptions? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _dialect = dialect ?? registry.Dialect;
    }

    /// <summary>Handles S1F3 (Selected Equipment Status Request) and returns S1F4.</summary>
    public SecsItem HandleS1F3(SecsItem? body)
    {
        List<GemId> svids = ReadRequestedIds(body, GemVariableKind.Svid, "S1F3");
        SecsItem[] values = new SecsItem[svids.Count];

        for (int i = 0; i < svids.Count; i++)
        {
            GemId svid = ResolveId(svids[i]);
            if (_registry.TryGetDefinition(svid, out GemVariableDefinition? def) &&
                def!.Kind == GemVariableKind.Svid &&
                _registry.TryGetValue(svid, out SecsItem? val) &&
                val != null)
            {
                values[i] = val;
            }
            else
            {
                values[i] = SecsItem.L();
            }
        }

        return SecsItem.L(values);
    }

    /// <summary>Handles S1F11 (Status Variable Namelist Request) and returns S1F12.</summary>
    public SecsItem HandleS1F11(SecsItem? body)
        => HandleVariableNamelist(body, GemVariableKind.Svid, "S1F11");

    /// <summary>Handles S1F21 (Data Variable Namelist Request) and returns S1F22.</summary>
    public SecsItem HandleS1F21(SecsItem? body)
        => HandleVariableNamelist(body, GemVariableKind.Dvid, "S1F21");

    private SecsItem HandleVariableNamelist(SecsItem? body, GemVariableKind kind, string messageName)
    {
        List<GemId> ids = ReadRequestedIds(body, kind, messageName);
        SecsItem[] items = new SecsItem[ids.Count];

        for (int i = 0; i < ids.Count; i++)
        {
            GemId rawId = ids[i];
            GemId resolvedId = ResolveId(rawId);
            if (_registry.TryGetDefinition(resolvedId, out GemVariableDefinition? def) &&
                def!.Kind == kind)
            {
                items[i] = SecsItem.L(
                    GemIdCodec.Encode(resolvedId, _dialect.IdFormat),
                    SecsItem.A(def.Name),
                    SecsItem.A(def.Units));
            }
            else
            {
                items[i] = SecsItem.L(
                    GemIdCodec.Encode(rawId, _dialect.IdFormat),
                    SecsItem.A(string.Empty),
                    SecsItem.A(string.Empty));
            }
        }

        return SecsItem.L(items);
    }

    /// <summary>Handles S2F13 (Equipment Constant Request) and returns S2F14.</summary>
    public SecsItem HandleS2F13(SecsItem? body)
    {
        List<GemId> ecids = ReadRequestedIds(body, GemVariableKind.Ecid, "S2F13");
        SecsItem[] values = new SecsItem[ecids.Count];

        for (int i = 0; i < ecids.Count; i++)
        {
            GemId ecid = ResolveId(ecids[i]);
            if (_registry.TryGetDefinition(ecid, out GemVariableDefinition? def) &&
                def!.Kind == GemVariableKind.Ecid &&
                _registry.TryGetValue(ecid, out SecsItem? val) &&
                val != null)
            {
                values[i] = val;
            }
            else
            {
                values[i] = SecsItem.L();
            }
        }

        return SecsItem.L(values);
    }

    /// <summary>Handles S2F15 (New Equipment Constant Send) and returns S2F16 EAC.</summary>
    public SecsItem HandleS2F15(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.List)
        {
            throw new FormatException("S2F15 body must be a List.");
        }

        List<(GemId Ecid, SecsItem Value)> updates = new(body.Count);
        for (int i = 0; i < body.Count; i++)
        {
            SecsItem pair = body[i];
            if (pair.Format != SecsItemFormat.List || pair.Count != 2)
            {
                throw new FormatException("S2F15 element must be a 2-item List <ECID, ECV>.");
            }

            GemId ecid = ResolveId(GemIdCodec.Decode(pair[0], "S2F15 ECID"));
            updates.Add((ecid, pair[1]));
        }

        byte eac = _registry.TrySetEcidBatch(updates);
        return SecsItem.B(eac);
    }

    /// <summary>Handles S2F29 (Equipment Constant Namelist Request) and returns S2F30.</summary>
    public SecsItem HandleS2F29(SecsItem? body)
    {
        List<GemId> ecids = ReadRequestedIds(body, GemVariableKind.Ecid, "S2F29");
        SecsItem[] items = new SecsItem[ecids.Count];

        for (int i = 0; i < ecids.Count; i++)
        {
            GemId rawId = ecids[i];
            GemId ecid = ResolveId(rawId);
            if (_registry.TryGetDefinition(ecid, out GemVariableDefinition? def) &&
                def!.Kind == GemVariableKind.Ecid)
            {
                items[i] = SecsItem.L(
                    GemIdCodec.Encode(ecid, _dialect.IdFormat),
                    SecsItem.A(def.Name),
                    def.MinValue ?? SecsItem.L(),
                    def.MaxValue ?? SecsItem.L(),
                    def.DefaultValue ?? SecsItem.L(),
                    SecsItem.A(def.Units));
            }
            else
            {
                items[i] = SecsItem.L(
                    GemIdCodec.Encode(rawId, _dialect.IdFormat),
                    SecsItem.A(string.Empty),
                    SecsItem.A(string.Empty),
                    SecsItem.A(string.Empty),
                    SecsItem.A(string.Empty),
                    SecsItem.A(string.Empty));
            }
        }

        return SecsItem.L(items);
    }

    private GemId ResolveId(GemId id)
        => GemIdCodec.Resolve(id, _dialect.IdFormat, candidate => _registry.TryGetDefinition(candidate, out _));

    private List<GemId> ReadRequestedIds(SecsItem? body, GemVariableKind kind, string messageName)
    {
        if (body is null)
        {
            return CollectAllIds(kind);
        }

        if (body.Format != SecsItemFormat.List)
        {
            throw new FormatException($"{messageName} body must be a List of IDs.");
        }

        if (body.Count == 0)
        {
            return CollectAllIds(kind);
        }

        List<GemId> ids = new(body.Count);
        for (int i = 0; i < body.Count; i++)
        {
            ids.Add(GemIdCodec.Decode(body[i], messageName));
        }

        return ids;
    }

    private List<GemId> CollectAllIds(GemVariableKind kind)
    {
        IReadOnlyList<GemVariableDefinition> defs = _registry.GetDefinitions(kind);
        List<GemId> ids = new(defs.Count);
        for (int i = 0; i < defs.Count; i++)
        {
            ids.Add(defs[i].Id);
        }

        return ids;
    }

    /// <summary>
    /// Decodes a SECS-II <c>DATAID</c> item accepting integer types (<c>U1/U2/U4/U8/I1/I2/I4/I8</c>) or non-empty <c>Ascii</c>.
    /// </summary>
    public static GemId ReadDataIdOrThrow(SecsItem? item, string context)
    {
        if (item is null)
        {
            throw new FormatException($"{context} expected a valid DATAID item but received null.");
        }

        return GemIdCodec.Decode(item, context);
    }

    internal static uint ReadUintOrThrow(SecsItem item, string context)
    {
        if (!TryReadUint(item, out uint value))
        {
            throw new FormatException($"{context} expected an unsigned integer item but received {item.Format}.");
        }

        return value;
    }

    internal static bool TryReadUint(SecsItem item, out uint value)
    {
        value = 0;
        if (item.Count != 1)
        {
            return false;
        }

        switch (item.Format)
        {
            case SecsItemFormat.U4:
                value = item.GetU4();
                return true;
            case SecsItemFormat.U2:
                value = item.GetU2();
                return true;
            case SecsItemFormat.U1:
                value = item.GetU1();
                return true;
            case SecsItemFormat.U8:
            {
                ulong v8 = item.GetU8();
                if (v8 > uint.MaxValue) return false;
                value = (uint)v8;
                return true;
            }
            case SecsItemFormat.I1:
            {
                sbyte s1 = item.GetI1();
                if (s1 < 0) return false;
                value = (uint)s1;
                return true;
            }
            case SecsItemFormat.I2:
            {
                short s2 = item.GetI2();
                if (s2 < 0) return false;
                value = (uint)s2;
                return true;
            }
            case SecsItemFormat.I4:
            {
                int s4 = item.GetI4();
                if (s4 < 0) return false;
                value = (uint)s4;
                return true;
            }
            case SecsItemFormat.I8:
            {
                long s8 = item.GetI8();
                if (s8 < 0 || s8 > uint.MaxValue) return false;
                value = (uint)s8;
                return true;
            }
            default:
                return false;
        }
    }
}
