namespace Kable.Gem300.E39;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Kable.Hsms.Secs2;

/// <summary>
/// Thread-safe in-memory <see cref="IE39ObjectStore"/> supporting type registration, specifier lookup, and S14F1 filters.
/// </summary>
public sealed class InMemoryE39ObjectStore : IE39ObjectStore
{
    private readonly object _sync = new();
    private readonly Dictionary<string, E39ObjectTypeDefinition> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, E39ObjectRecord>> _objects = new(StringComparer.Ordinal);

    public void RegisterObjectType(E39ObjectTypeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.ObjectType))
        {
            throw new ArgumentException("ObjectType cannot be null or whitespace.", nameof(definition));
        }

        lock (_sync)
        {
            _types[definition.ObjectType] = definition;
            if (!_objects.ContainsKey(definition.ObjectType))
            {
                _objects[definition.ObjectType] = new Dictionary<string, E39ObjectRecord>(StringComparer.Ordinal);
            }
        }
    }

    public bool TryGetObjectType(string objectType, [NotNullWhen(true)] out E39ObjectTypeDefinition? definition)
    {
        if (string.IsNullOrEmpty(objectType))
        {
            definition = null;
            return false;
        }

        lock (_sync)
        {
            return _types.TryGetValue(objectType, out definition);
        }
    }

    public IReadOnlyList<string> GetObjectTypes()
    {
        lock (_sync)
        {
            var result = new List<string>(_types.Keys);
            result.Sort(StringComparer.Ordinal);
            return result;
        }
    }

    public bool TryAdd(E39ObjectRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_sync)
        {
            Dictionary<string, E39ObjectRecord> bucket = GetOrCreateBucketLocked(record.ObjectType);
            return bucket.TryAdd(record.ObjectId, record);
        }
    }

    public void Upsert(E39ObjectRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_sync)
        {
            Dictionary<string, E39ObjectRecord> bucket = GetOrCreateBucketLocked(record.ObjectType);
            bucket[record.ObjectId] = record;
        }
    }

    public bool TryGet(string objectType, string objectId, [NotNullWhen(true)] out E39ObjectRecord? record)
    {
        if (string.IsNullOrEmpty(objectType) || string.IsNullOrEmpty(objectId))
        {
            record = null;
            return false;
        }

        lock (_sync)
        {
            if (_objects.TryGetValue(objectType, out Dictionary<string, E39ObjectRecord>? bucket))
            {
                return bucket.TryGetValue(objectId, out record);
            }
        }

        record = null;
        return false;
    }

    public bool TryResolveSpecifier(
        string objectSpecifier,
        string? fallbackObjectType,
        [NotNullWhen(true)] out E39ObjectRecord? record)
    {
        record = null;
        if (string.IsNullOrWhiteSpace(objectSpecifier))
        {
            return false;
        }

        (string? parsedType, string parsedId) = ParseSpecifier(objectSpecifier);
        string? effectiveType = !string.IsNullOrEmpty(parsedType) ? parsedType : fallbackObjectType;

        lock (_sync)
        {
            if (!string.IsNullOrEmpty(effectiveType))
            {
                return _objects.TryGetValue(effectiveType, out Dictionary<string, E39ObjectRecord>? bucket) &&
                       bucket.TryGetValue(parsedId, out record);
            }

            foreach (Dictionary<string, E39ObjectRecord> bucket in _objects.Values)
            {
                if (bucket.TryGetValue(parsedId, out E39ObjectRecord? candidate))
                {
                    if (record is not null)
                    {
                        record = null;
                        return false;
                    }

                    record = candidate;
                }
            }

            return record is not null;
        }
    }

    public bool Remove(string objectType, string objectId)
    {
        if (string.IsNullOrEmpty(objectType) || string.IsNullOrEmpty(objectId))
        {
            return false;
        }

        lock (_sync)
        {
            return _objects.TryGetValue(objectType, out Dictionary<string, E39ObjectRecord>? bucket) &&
                   bucket.Remove(objectId);
        }
    }

    public IReadOnlyList<E39ObjectRecord> Query(
        string? objectType,
        IReadOnlyList<string>? objectIds = null,
        IReadOnlyList<E39AttributeFilter>? filters = null)
    {
        List<E39ObjectRecord> candidates = CollectCandidates(objectType, objectIds);
        if (filters is null || filters.Count == 0)
        {
            return candidates;
        }

        var matched = new List<E39ObjectRecord>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            E39ObjectRecord record = candidates[i];
            if (MatchesAllFilters(record, filters))
            {
                matched.Add(record);
            }
        }

        return matched;
    }

    internal static (string? ObjectType, string ObjectId) ParseSpecifier(string specifier)
    {
        int colonIdx = specifier.IndexOf(':', StringComparison.Ordinal);
        if (colonIdx > 0 && colonIdx < specifier.Length - 1)
        {
            return (specifier[..colonIdx], specifier[(colonIdx + 1)..]);
        }

        int equalsIdx = specifier.IndexOf('=', StringComparison.Ordinal);
        if (equalsIdx > 0 && equalsIdx < specifier.Length - 1)
        {
            return (specifier[..equalsIdx], specifier[(equalsIdx + 1)..]);
        }

        return (null, specifier);
    }

    private List<E39ObjectRecord> CollectCandidates(string? objectType, IReadOnlyList<string>? objectIds)
    {
        var result = new List<E39ObjectRecord>();
        lock (_sync)
        {
            if (!string.IsNullOrEmpty(objectType))
            {
                if (_objects.TryGetValue(objectType, out Dictionary<string, E39ObjectRecord>? bucket))
                {
                    CollectFromBucket(bucket, objectIds, result);
                }

                return result;
            }

            foreach (Dictionary<string, E39ObjectRecord> bucket in _objects.Values)
            {
                CollectFromBucket(bucket, objectIds, result);
            }

            return result;
        }
    }

    private static void CollectFromBucket(
        Dictionary<string, E39ObjectRecord> bucket,
        IReadOnlyList<string>? objectIds,
        List<E39ObjectRecord> target)
    {
        if (objectIds is { Count: > 0 })
        {
            for (int i = 0; i < objectIds.Count; i++)
            {
                if (bucket.TryGetValue(objectIds[i], out E39ObjectRecord? record))
                {
                    target.Add(record);
                }
            }

            return;
        }

        foreach (E39ObjectRecord record in bucket.Values)
        {
            target.Add(record);
        }

        target.Sort(static (a, b) => string.CompareOrdinal(a.ObjectId, b.ObjectId));
    }

    private Dictionary<string, E39ObjectRecord> GetOrCreateBucketLocked(string objectType)
    {
        if (!_objects.TryGetValue(objectType, out Dictionary<string, E39ObjectRecord>? bucket))
        {
            bucket = new Dictionary<string, E39ObjectRecord>(StringComparer.Ordinal);
            _objects[objectType] = bucket;
        }

        return bucket;
    }

    private static bool MatchesAllFilters(E39ObjectRecord record, IReadOnlyList<E39AttributeFilter> filters)
    {
        for (int i = 0; i < filters.Count; i++)
        {
            if (!E39FilterEvaluator.Matches(record, filters[i]))
            {
                return false;
            }
        }

        return true;
    }
}
