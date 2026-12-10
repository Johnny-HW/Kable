namespace Kable.Gem300.E39;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Thread-safe SEMI E39 managed object instance holding static and live dynamic attributes.
/// </summary>
public sealed class E39ObjectRecord
{
    private readonly object _sync = new();
    private readonly Dictionary<string, AttributeEntry> _attributes = new(StringComparer.Ordinal);

    public E39ObjectRecord(string objectType, string objectId, DateTimeOffset? createdAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectType);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectId);

        ObjectType = objectType;
        ObjectId = objectId;
        CreatedAtUtc = createdAtUtc ?? DateTimeOffset.UtcNow;
    }

    public string ObjectType { get; }
    public string ObjectId { get; }
    public string ObjectSpecifier => $"{ObjectType}:{ObjectId}";
    public DateTimeOffset CreatedAtUtc { get; }

    public void SetStaticAttribute(
        string name,
        SecsItem value,
        bool readOnly = false,
        Func<SecsItem, bool>? validator = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        lock (_sync)
        {
            _attributes[name] = new AttributeEntry(value, provider: null, readOnly, validator);
        }
    }

    public void SetDynamicAttribute(string name, Func<SecsItem> provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(provider);

        lock (_sync)
        {
            _attributes[name] = new AttributeEntry(value: null, provider, readOnly: true, validator: null);
        }
    }

    public bool TryGetAttribute(string name, out SecsItem? value)
    {
        Func<SecsItem>? provider = null;
        lock (_sync)
        {
            if (!_attributes.TryGetValue(name, out AttributeEntry? entry))
            {
                value = null;
                return false;
            }

            if (entry.Provider is null)
            {
                value = entry.Value;
                return value is not null;
            }

            provider = entry.Provider;
        }

        value = provider();
        return value is not null;
    }

    public bool TrySetAttribute(string name, SecsItem value, out Gem300Error? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        lock (_sync)
        {
            if (!_attributes.TryGetValue(name, out AttributeEntry? entry))
            {
                error = new Gem300Error(Gem300ErrorCodes.UnknownAttributeName, $"Unknown attribute '{name}'.");
                return false;
            }

            if (entry.ReadOnly || entry.Provider is not null)
            {
                error = new Gem300Error(
                    Gem300ErrorCodes.ReadOnlyAttributeAccessDenied,
                    $"Attribute '{name}' is read-only.");
                return false;
            }

            if (entry.Validator is not null && !entry.Validator(value))
            {
                error = new Gem300Error(
                    Gem300ErrorCodes.InvalidAttributeValue,
                    $"Invalid value for attribute '{name}'.");
                return false;
            }

            entry.Value = value;
            error = null;
            return true;
        }
    }

    public IReadOnlyList<string> GetAttributeNames()
    {
        lock (_sync)
        {
            var names = new List<string>(_attributes.Keys);
            names.Sort(StringComparer.Ordinal);
            return names;
        }
    }

    public IReadOnlyList<KeyValuePair<string, SecsItem>> GetAttributesSnapshot(
        IReadOnlyList<string>? requestedNames,
        ICollection<Gem300Error>? missingErrors = null)
    {
        List<string> targetNames;
        if (requestedNames is { Count: > 0 })
        {
            targetNames = [.. requestedNames];
        }
        else
        {
            targetNames = [.. GetAttributeNames()];
        }

        var result = new List<KeyValuePair<string, SecsItem>>(targetNames.Count);
        for (int i = 0; i < targetNames.Count; i++)
        {
            string attrName = targetNames[i];
            if (TryGetAttribute(attrName, out SecsItem? value) && value is not null)
            {
                result.Add(new KeyValuePair<string, SecsItem>(attrName, value));
            }
            else
            {
                missingErrors?.Add(new Gem300Error(
                    Gem300ErrorCodes.UnknownAttributeName,
                    $"Unknown attribute '{attrName}' on '{ObjectSpecifier}'."));
            }
        }

        return result;
    }

    private sealed class AttributeEntry(
        SecsItem? value,
        Func<SecsItem>? provider,
        bool readOnly,
        Func<SecsItem, bool>? validator)
    {
        public SecsItem? Value { get; set; } = value;
        public Func<SecsItem>? Provider { get; } = provider;
        public bool ReadOnly { get; } = readOnly;
        public Func<SecsItem, bool>? Validator { get; } = validator;
    }
}
