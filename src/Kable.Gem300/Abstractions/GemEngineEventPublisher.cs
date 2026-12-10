namespace Kable.Gem300.Abstractions;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Bridges <see cref="IGemEngine"/> role bindings, variables, and S6F11 event reporting for GEM300 services.
/// </summary>
public sealed class GemEngineEventPublisher : IGem300EventPublisher
{
    private readonly IGemEngine _engine;

    public GemEngineEventPublisher(IGemEngine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    public GemRoleBindingMap Roles => _engine.Roles;

    public GemIdFormat IdFormat => _engine.Options.Dialect.IdFormat;

    public void UpdateSemanticVariable(string semanticRole, SecsItem value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(semanticRole);
        ArgumentNullException.ThrowIfNull(value);

        if (_engine.Roles.TryGetId(semanticRole, out GemId vid))
        {
            _engine.Variables.SetValue(vid, value);
        }
    }

    public async Task<bool> TryTriggerSemanticEventAsync(
        string semanticRole,
        IReadOnlyDictionary<string, SecsItem>? roleVariables = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(semanticRole);

        if (roleVariables is not null)
        {
            foreach (KeyValuePair<string, SecsItem> kvp in roleVariables)
            {
                if (_engine.Roles.TryGetId(kvp.Key, out GemId vid))
                {
                    _engine.Variables.SetValue(vid, kvp.Value);
                }
            }
        }

        if (!_engine.Roles.TryGetId(semanticRole, out GemId ceid))
        {
            return false;
        }

        Dictionary<GemId, SecsItem>? dvidOverrides = null;
        if (roleVariables is { Count: > 0 })
        {
            foreach (KeyValuePair<string, SecsItem> kvp in roleVariables)
            {
                if (_engine.Roles.TryGetId(kvp.Key, out GemId dvid))
                {
                    dvidOverrides ??= new Dictionary<GemId, SecsItem>(roleVariables.Count);
                    dvidOverrides[dvid] = kvp.Value;
                }
            }
        }

        return await _engine.TriggerEventAsync(ceid, dvidOverrides, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// No-op event publisher used when GEM300 services run standalone without an attached <see cref="IGemEngine"/>.
/// </summary>
internal sealed class NullGem300EventPublisher : IGem300EventPublisher
{
    public static NullGem300EventPublisher Instance { get; } = new();

    public GemRoleBindingMap Roles { get; } = new();

    public GemIdFormat IdFormat => GemIdFormat.U4;

    public void UpdateSemanticVariable(string semanticRole, SecsItem value)
    {
    }

    public Task<bool> TryTriggerSemanticEventAsync(
        string semanticRole,
        IReadOnlyDictionary<string, SecsItem>? roleVariables = null,
        CancellationToken ct = default)
        => Task.FromResult(false);
}
