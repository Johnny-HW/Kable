namespace Kable.Eda.E132;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

/// <summary>
/// Manages SEMI E132 client authentication, ACL role enforcement, concurrent session quotas, and lease expiry.
/// </summary>
public sealed class E132SessionManager
{
    private const int MaxRememberedExpiredSessions = 1024;
    private readonly object _sync = new();
    private readonly E132Options _options;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, E132ClientEntry> _clients = new(StringComparer.Ordinal);
    private readonly Dictionary<string, E132Session> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expiredSessionIds = new(StringComparer.Ordinal);

    public E132SessionManager(E132Options? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new E132Options();
        _options.Validate();
        _timeProvider = timeProvider ?? _options.TimeProvider ?? TimeProvider.System;

        for (int i = 0; i < _options.AllowedClients.Count; i++)
        {
            E132ClientEntry client = _options.AllowedClients[i];
            if (!string.IsNullOrWhiteSpace(client.ClientId))
            {
                _clients[client.ClientId] = client;
            }
        }
    }

    public int ActiveSessionCount
    {
        get
        {
            lock (_sync)
            {
                _ = PurgeExpiredLocked(_timeProvider.GetUtcNow());
                return _sessions.Count;
            }
        }
    }

    public void RegisterClient(E132ClientEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.ClientId))
        {
            throw new ArgumentException("ClientId cannot be empty.", nameof(entry));
        }

        if (string.IsNullOrEmpty(entry.Credential))
        {
            throw new ArgumentException("Credential cannot be empty.", nameof(entry));
        }

        if (!Enum.IsDefined(entry.MaxRole))
        {
            throw new ArgumentOutOfRangeException(nameof(entry), entry.MaxRole, "Unsupported E132Role.");
        }

        lock (_sync)
        {
            _clients[entry.ClientId] = entry;
        }
    }

    public bool RemoveClient(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return false;
        }

        lock (_sync)
        {
            return _clients.Remove(clientId);
        }
    }

    public E132SessionResult EstablishSession(E132EstablishRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        TimeSpan leaseDuration = request.RequestedLeaseDuration ?? _options.DefaultLeaseDuration;

        lock (_sync)
        {
            if (E132CredentialValidator.ValidateEstablishRequest(request, _options, _clients) is { } validationError)
            {
                return validationError;
            }

            _ = PurgeExpiredLocked(now);
            if (_sessions.Count >= _options.MaxConcurrentSessions)
            {
                return E132CredentialValidator.Fail(
                    E132RejectReason.MaxSessionsReached,
                    $"Concurrent session limit ({_options.MaxConcurrentSessions}) reached.");
            }

            string sessionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var session = new E132Session(sessionId, request.ClientId, request.RequestedRole, now, now + leaseDuration);
            _sessions[sessionId] = session;
            return new E132SessionResult(true, session, E132RejectReason.None);
        }
    }

    public E132SessionResult RenewLease(string sessionId, TimeSpan? requestedLeaseDuration = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return E132CredentialValidator.Fail(E132RejectReason.SessionNotFound, "SessionId cannot be empty.");
        }

        TimeSpan leaseDuration = requestedLeaseDuration ?? _options.DefaultLeaseDuration;
        if (leaseDuration <= TimeSpan.Zero || leaseDuration > _options.MaxLeaseDuration)
        {
            return E132CredentialValidator.Fail(E132RejectReason.InvalidLeaseDuration, "Requested lease duration is out of range.");
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out E132Session? existing))
            {
                E132RejectReason reason = _expiredSessionIds.Contains(sessionId)
                    ? E132RejectReason.SessionExpired
                    : E132RejectReason.SessionNotFound;
                return E132CredentialValidator.Fail(reason, $"Session '{sessionId}' is unavailable ({reason}).");
            }

            if (existing.ExpiresAt <= now)
            {
                MarkExpiredLocked(sessionId);
                return E132CredentialValidator.Fail(E132RejectReason.SessionExpired, $"Session '{sessionId}' has expired.");
            }

            E132Session renewed = existing with { ExpiresAt = now + leaseDuration };
            _sessions[sessionId] = renewed;
            return new E132SessionResult(true, renewed, E132RejectReason.None);
        }
    }

    public bool TerminateSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        lock (_sync)
        {
            _ = _expiredSessionIds.Remove(sessionId);
            return _sessions.Remove(sessionId);
        }
    }

    public bool TryAuthorize(
        string sessionId,
        E132Role requiredRole,
        [NotNullWhen(true)] out E132Session? session,
        out E132RejectReason reason)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            session = null;
            reason = E132RejectReason.SessionNotFound;
            return false;
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out E132Session? found))
            {
                session = null;
                reason = _expiredSessionIds.Contains(sessionId)
                    ? E132RejectReason.SessionExpired
                    : E132RejectReason.SessionNotFound;
                return false;
            }

            if (found.ExpiresAt <= now)
            {
                MarkExpiredLocked(sessionId);
                session = null;
                reason = E132RejectReason.SessionExpired;
                return false;
            }

            if (found.Role < requiredRole)
            {
                session = null;
                reason = E132RejectReason.InsufficientRole;
                return false;
            }

            session = found;
            reason = E132RejectReason.None;
            return true;
        }
    }

    public IReadOnlyList<E132Session> GetActiveSessions()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_sync)
        {
            _ = PurgeExpiredLocked(now);
            List<E132Session> snapshot = new(_sessions.Count);
            foreach (E132Session s in _sessions.Values)
            {
                snapshot.Add(s);
            }

            return snapshot;
        }
    }

    public int PurgeExpiredSessions()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_sync)
        {
            return PurgeExpiredLocked(now);
        }
    }

    private int PurgeExpiredLocked(DateTimeOffset now)
    {
        List<string>? expired = null;
        foreach (KeyValuePair<string, E132Session> kvp in _sessions)
        {
            if (kvp.Value.ExpiresAt <= now)
            {
                expired ??= [];
                expired.Add(kvp.Key);
            }
        }

        if (expired is null)
        {
            return 0;
        }

        for (int i = 0; i < expired.Count; i++)
        {
            MarkExpiredLocked(expired[i]);
        }

        return expired.Count;
    }

    private void MarkExpiredLocked(string sessionId)
    {
        _ = _sessions.Remove(sessionId);
        if (_expiredSessionIds.Count >= MaxRememberedExpiredSessions)
        {
            _expiredSessionIds.Clear();
        }

        _ = _expiredSessionIds.Add(sessionId);
    }
}
