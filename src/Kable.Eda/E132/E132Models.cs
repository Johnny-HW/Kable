namespace Kable.Eda.E132;

using System;
using System.Collections.Generic;

/// <summary>
/// SEMI E132 access control roles ordered by ascending privilege.
/// </summary>
public enum E132Role
{
    ReadOnly = 0,
    DataCollection = 1,
    Admin = 2
}

/// <summary>
/// Reason a SEMI E132 session establishment, renewal, or authorization request was rejected.
/// </summary>
public enum E132RejectReason
{
    None = 0,
    UnknownClient = 1,
    InvalidCredential = 2,
    InsufficientRole = 3,
    MaxSessionsReached = 4,
    SessionNotFound = 5,
    SessionExpired = 6,
    InvalidLeaseDuration = 7,
    ClientDisabled = 8
}

/// <summary>
/// Whitelisted client credential and maximum authorized role.
/// </summary>
public sealed record E132ClientEntry(
    string ClientId,
    string Credential,
    E132Role MaxRole = E132Role.Admin,
    bool Enabled = true);

/// <summary>
/// Request payload for establishing an authenticated E132 client session.
/// </summary>
public sealed record E132EstablishRequest(
    string ClientId,
    string Credential,
    E132Role RequestedRole = E132Role.DataCollection,
    TimeSpan? RequestedLeaseDuration = null);

/// <summary>
/// Active authenticated SEMI E132 session descriptor.
/// </summary>
public sealed record E132Session(
    string SessionId,
    string ClientId,
    E132Role Role,
    DateTimeOffset EstablishedAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// Result of an E132 session establish or lease renewal operation.
/// </summary>
public sealed record E132SessionResult(
    bool Succeeded,
    E132Session? Session,
    E132RejectReason RejectReason,
    string? Message = null);

/// <summary>
/// Configuration options for <see cref="E132SessionManager"/>.
/// </summary>
public sealed class E132Options
{
    public int MaxConcurrentSessions { get; set; } = 16;
    public TimeSpan DefaultLeaseDuration { get; set; } = TimeSpan.FromMinutes(15);
    public TimeSpan MaxLeaseDuration { get; set; } = TimeSpan.FromHours(1);
    public bool RequireClientWhitelist { get; set; } = true;
    public List<E132ClientEntry> AllowedClients { get; } = [];
    public TimeProvider? TimeProvider { get; set; }

    public void Validate()
        => ValidateValues(MaxConcurrentSessions, DefaultLeaseDuration, MaxLeaseDuration);

    private static void ValidateValues(
        int maxConcurrentSessions,
        TimeSpan defaultLeaseDuration,
        TimeSpan maxLeaseDuration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrentSessions, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(defaultLeaseDuration, TimeSpan.Zero);
        if (maxLeaseDuration < defaultLeaseDuration)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxLeaseDuration),
                maxLeaseDuration,
                "MaxLeaseDuration cannot be less than DefaultLeaseDuration.");
        }
    }
}
