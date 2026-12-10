namespace Kable.OpcUa;

using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using Opc.Ua;

public sealed class OpcUaOptions
{
    public string EndpointUrl { get; set; } = "opc.tcp://localhost:4840";
    public bool AutoAcceptUntrustedCertificates { get; set; }
    public uint SessionTimeoutMs { get; set; } = 60000;
    public MessageSecurityMode SecurityMode { get; set; } = MessageSecurityMode.SignAndEncrypt;
    public string SecurityPolicyUri { get; set; } = SecurityPolicies.Basic256Sha256;
    public string PkiRootPath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kable", "pki");
    public string? UserName { get; set; }
    public string? Password { get; set; }
    /// <summary>Certificate identity with a private key. The caller retains ownership.</summary>
    public X509Certificate2? UserCertificate { get; set; }
    public int KeepAliveIntervalMs { get; set; } = 5000;
    public int MaxConsecutiveBadKeepAlives { get; set; } = 3;
    public TimeSpan ReconnectInitialDelay { get; set; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan ReconnectMaxDelay { get; set; } = TimeSpan.FromSeconds(30);
    public bool EnableAutoReconnect { get; set; } = true;
    public TimeProvider? TimeProvider { get; set; }

    internal OpcUaOptions Snapshot()
    {
        if (!Uri.TryCreate(EndpointUrl, UriKind.Absolute, out _)) ThrowArgument("An absolute OPC UA endpoint is required.", nameof(EndpointUrl));
        if (SessionTimeoutMs == 0 || SessionTimeoutMs > int.MaxValue) ThrowOutOfRange(nameof(SessionTimeoutMs));
        if (SecurityMode is not (MessageSecurityMode.None or MessageSecurityMode.Sign or MessageSecurityMode.SignAndEncrypt))
            ThrowOutOfRange(nameof(SecurityMode));
        if (string.IsNullOrWhiteSpace(SecurityPolicyUri) ||
            (SecurityMode == MessageSecurityMode.None) != string.Equals(SecurityPolicyUri, SecurityPolicies.None, StringComparison.Ordinal))
            ThrowArgument("Security mode and policy must agree.", nameof(SecurityPolicyUri));
        if (UserName != null && UserCertificate != null) ThrowArgument("Choose one user identity.", nameof(UserCertificate));
        if (UserName != null && SecurityMode != MessageSecurityMode.SignAndEncrypt)
            ThrowArgument("Username credentials require SignAndEncrypt.", nameof(UserName));
        if (Password != null && UserName == null) ThrowArgument("Password requires a username.", nameof(Password));
        if (UserCertificate != null && !UserCertificate.HasPrivateKey) ThrowArgument("User certificate requires its private key.", nameof(UserCertificate));
        if (KeepAliveIntervalMs <= 0) ThrowOutOfRange(nameof(KeepAliveIntervalMs));
        if (MaxConsecutiveBadKeepAlives <= 0) ThrowOutOfRange(nameof(MaxConsecutiveBadKeepAlives));
        if (ReconnectInitialDelay <= TimeSpan.Zero || ReconnectInitialDelay.TotalMilliseconds > int.MaxValue)
            ThrowOutOfRange(nameof(ReconnectInitialDelay));
        if (ReconnectMaxDelay < ReconnectInitialDelay || ReconnectMaxDelay.TotalMilliseconds > int.MaxValue)
            ThrowOutOfRange(nameof(ReconnectMaxDelay));

        return new OpcUaOptions
        {
            EndpointUrl = EndpointUrl,
            AutoAcceptUntrustedCertificates = AutoAcceptUntrustedCertificates,
            SessionTimeoutMs = SessionTimeoutMs,
            SecurityMode = SecurityMode,
            SecurityPolicyUri = SecurityPolicyUri,
            PkiRootPath = Path.GetFullPath(PkiRootPath),
            UserName = UserName,
            Password = Password,
            UserCertificate = UserCertificate,
            KeepAliveIntervalMs = KeepAliveIntervalMs,
            MaxConsecutiveBadKeepAlives = MaxConsecutiveBadKeepAlives,
            ReconnectInitialDelay = ReconnectInitialDelay,
            ReconnectMaxDelay = ReconnectMaxDelay,
            EnableAutoReconnect = EnableAutoReconnect,
            TimeProvider = TimeProvider
        };
    }

    private static void ThrowArgument(string message, string paramName) => throw new ArgumentException(message, paramName);
    private static void ThrowOutOfRange(string paramName) => throw new ArgumentOutOfRangeException(paramName);
}
