namespace Kable.Gem300.E39;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Resolves E39 object specifiers, instance lists, and creation object IDs against <see cref="IE39ObjectStore"/>.
/// </summary>
internal static class E39TargetResolver
{
    public static IReadOnlyList<E39ObjectRecord> ResolveQueryTargets(
        IE39ObjectStore store,
        string objectSpecifier,
        string objectType,
        IReadOnlyList<string> objectIds,
        IReadOnlyList<E39AttributeFilter>? filters,
        List<Gem300Error> errors)
    {
        if (objectIds.Count == 0 && !string.IsNullOrWhiteSpace(objectSpecifier))
        {
            string? fallbackType = string.IsNullOrEmpty(objectType) ? null : objectType;
            if (store.TryResolveSpecifier(objectSpecifier, fallbackType, out E39ObjectRecord? single))
            {
                if (filters is not { Count: > 0 } || store.Query(single.ObjectType, [single.ObjectId], filters).Count > 0)
                {
                    return [single];
                }

                return [];
            }

            errors.Add(new Gem300Error(
                Gem300ErrorCodes.UnknownObjectInSpecifier,
                $"Unknown object specifier '{objectSpecifier}'."));
            return [];
        }

        IReadOnlyList<E39ObjectRecord> matched = store.Query(objectType, objectIds, filters);
        if (objectIds.Count > 0 && matched.Count < objectIds.Count)
        {
            var foundIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < matched.Count; i++)
            {
                foundIds.Add(matched[i].ObjectId);
            }

            for (int i = 0; i < objectIds.Count; i++)
            {
                if (!foundIds.Contains(objectIds[i]))
                {
                    errors.Add(new Gem300Error(
                        Gem300ErrorCodes.UnknownObjectInstance,
                        $"Unknown object instance '{objectIds[i]}'."));
                }
            }
        }

        return matched;
    }

    public static E39ObjectRecord? ResolveSingleTarget(
        IE39ObjectStore store,
        string objectSpecifier,
        string? objectType,
        IReadOnlyList<string> objectIds,
        IReadOnlyDictionary<string, SecsItem> attrs,
        List<Gem300Error> errors)
    {
        string? candidateId = objectIds.Count > 0 ? objectIds[0] : null;
        if (!string.IsNullOrEmpty(candidateId) && !string.IsNullOrEmpty(objectType))
        {
            if (store.TryGet(objectType, candidateId, out E39ObjectRecord? found))
            {
                return found;
            }

            errors.Add(new Gem300Error(
                Gem300ErrorCodes.UnknownObjectInstance,
                $"Unknown object '{objectType}:{candidateId}'."));
            return null;
        }

        string effectiveSpec = !string.IsNullOrWhiteSpace(objectSpecifier)
            ? objectSpecifier
            : (attrs.TryGetValue("OBJID", out SecsItem? idItem) && idItem.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8
                ? idItem.GetString()
                : candidateId ?? string.Empty);

        string? fallbackType = string.IsNullOrEmpty(objectType) ? null : objectType;
        if (store.TryResolveSpecifier(effectiveSpec, fallbackType, out E39ObjectRecord? resolved))
        {
            return resolved;
        }

        errors.Add(new Gem300Error(
            Gem300ErrorCodes.UnknownObjectInSpecifier,
            $"Unknown object specifier '{effectiveSpec}'."));
        return null;
    }

    public static string ResolveCreateObjectId(E39CreateObjectRequest req, TimeProvider timeProvider)
    {
        if (req.Attributes.TryGetValue("OBJID", out SecsItem? attrId) &&
            attrId.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8 &&
            !string.IsNullOrWhiteSpace(attrId.GetString()))
        {
            return attrId.GetString();
        }

        if (!string.IsNullOrWhiteSpace(req.ObjectSpecifier))
        {
            (_, string parsedId) = InMemoryE39ObjectStore.ParseSpecifier(req.ObjectSpecifier);
            return parsedId;
        }

        return $"OBJ-{timeProvider.GetUtcNow().ToUnixTimeMilliseconds()}";
    }
}
