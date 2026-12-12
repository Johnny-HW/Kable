namespace Kable.Eda.E132;

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

internal static class E132CredentialValidator
{
    public static E132SessionResult? ValidateEstablishRequest(
        E132EstablishRequest request,
        E132Options options,
        Dictionary<string, E132ClientEntry> clients)
    {
        if (string.IsNullOrWhiteSpace(request.ClientId))
        {
            return Fail(E132RejectReason.UnknownClient, "ClientId cannot be empty.");
        }

        if (string.IsNullOrEmpty(request.Credential))
        {
            return Fail(E132RejectReason.InvalidCredential, "Credential cannot be empty.");
        }

        if (!Enum.IsDefined(request.RequestedRole))
        {
            return Fail(E132RejectReason.InsufficientRole, "Requested role is undefined.");
        }

        TimeSpan leaseDuration = request.RequestedLeaseDuration ?? options.DefaultLeaseDuration;
        if (leaseDuration <= TimeSpan.Zero || leaseDuration > options.MaxLeaseDuration)
        {
            return Fail(E132RejectReason.InvalidLeaseDuration, "Requested lease duration is out of range.");
        }

        if (clients.TryGetValue(request.ClientId, out E132ClientEntry? entry))
        {
            if (!entry.Enabled)
            {
                return Fail(E132RejectReason.ClientDisabled, $"Client '{request.ClientId}' is disabled.");
            }

            if (!FixedTimeSecretEquals(entry.Credential, request.Credential))
            {
                return Fail(E132RejectReason.InvalidCredential, $"Invalid credential for client '{request.ClientId}'.");
            }

            if (request.RequestedRole > entry.MaxRole)
            {
                return Fail(
                    E132RejectReason.InsufficientRole,
                    $"Client '{request.ClientId}' is limited to role {entry.MaxRole}.");
            }
        }
        else if (options.RequireClientWhitelist)
        {
            return Fail(E132RejectReason.UnknownClient, $"Client '{request.ClientId}' is not whitelisted.");
        }

        return null;
    }

    public static bool FixedTimeSecretEquals(string expected, string actual)
    {
        Span<byte> expectedHash = stackalloc byte[32];
        Span<byte> actualHash = stackalloc byte[32];
        _ = SHA256.HashData(Encoding.UTF8.GetBytes(expected), expectedHash);
        _ = SHA256.HashData(Encoding.UTF8.GetBytes(actual), actualHash);
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }

    public static E132SessionResult Fail(E132RejectReason reason, string message)
        => new(false, null, reason, message);
}
