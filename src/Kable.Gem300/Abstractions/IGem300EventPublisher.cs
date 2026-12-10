namespace Kable.Gem300.Abstractions;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Publishes SEMI GEM300 semantic collection events and status variable updates using symbolic <see cref="GemSemanticRoles"/>.
/// </summary>
public interface IGem300EventPublisher
{
    GemRoleBindingMap Roles { get; }
    GemIdFormat IdFormat { get; }

    void UpdateSemanticVariable(string semanticRole, SecsItem value);

    Task<bool> TryTriggerSemanticEventAsync(
        string semanticRole,
        IReadOnlyDictionary<string, SecsItem>? roleVariables = null,
        CancellationToken ct = default);
}
