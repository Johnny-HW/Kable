namespace Kable.Gem.Models;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

/// <summary>
/// Thread-safe bidirectional mapping between symbolic <see cref="GemSemanticRoles"/> and fab-specific <see cref="GemId"/> values.
/// </summary>
public sealed class GemRoleBindingMap
{
    private readonly object _sync = new();
    private readonly Dictionary<string, GemId> _roleToId = new(StringComparer.Ordinal);
    private readonly Dictionary<GemId, string> _idToRole = [];

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _roleToId.Count;
            }
        }
    }

    public void Bind(string role, GemId id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        lock (_sync)
        {
            if (_roleToId.TryGetValue(role, out GemId previousId))
            {
                _idToRole.Remove(previousId);
            }

            if (_idToRole.TryGetValue(id, out string? previousRole))
            {
                _roleToId.Remove(previousRole);
            }

            _roleToId[role] = id;
            _idToRole[id] = role;
        }
    }

    public bool TryGetId(string role, out GemId id)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            id = default;
            return false;
        }

        lock (_sync)
        {
            return _roleToId.TryGetValue(role, out id);
        }
    }

    public bool TryGetRole(GemId id, [NotNullWhen(true)] out string? role)
    {
        lock (_sync)
        {
            return _idToRole.TryGetValue(id, out role);
        }
    }

    public bool UnbindRole(string role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return false;
        }

        lock (_sync)
        {
            if (!_roleToId.Remove(role, out GemId id))
            {
                return false;
            }

            _idToRole.Remove(id);
            return true;
        }
    }

    public bool UnbindId(GemId id)
    {
        lock (_sync)
        {
            if (!_idToRole.Remove(id, out string? role))
            {
                return false;
            }

            _roleToId.Remove(role);
            return true;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _roleToId.Clear();
            _idToRole.Clear();
        }
    }

    public IReadOnlyDictionary<string, GemId> Snapshot()
    {
        lock (_sync)
        {
            return new Dictionary<string, GemId>(_roleToId, StringComparer.Ordinal);
        }
    }
}
