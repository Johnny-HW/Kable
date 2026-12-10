namespace Kable.Gem300.E39;

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

/// <summary>
/// Registry and query store for SEMI E39 object type definitions and live object instances.
/// </summary>
public interface IE39ObjectStore
{
    void RegisterObjectType(E39ObjectTypeDefinition definition);

    bool TryGetObjectType(string objectType, [NotNullWhen(true)] out E39ObjectTypeDefinition? definition);

    IReadOnlyList<string> GetObjectTypes();

    bool TryAdd(E39ObjectRecord record);

    void Upsert(E39ObjectRecord record);

    bool TryGet(string objectType, string objectId, [NotNullWhen(true)] out E39ObjectRecord? record);

    bool TryResolveSpecifier(
        string objectSpecifier,
        string? fallbackObjectType,
        [NotNullWhen(true)] out E39ObjectRecord? record);

    bool Remove(string objectType, string objectId);

    IReadOnlyList<E39ObjectRecord> Query(
        string? objectType,
        IReadOnlyList<string>? objectIds = null,
        IReadOnlyList<E39AttributeFilter>? filters = null);
}
