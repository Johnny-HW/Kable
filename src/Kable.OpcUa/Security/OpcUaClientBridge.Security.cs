namespace Kable.OpcUa;

using System.Diagnostics.CodeAnalysis;
using System.Text;
using Opc.Ua;

public sealed partial class OpcUaClientBridge
{
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP002:Dispose member", Justification = "Disposed in DisposeIdentity via IAsyncDisposable.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP006:Implement IDisposable", Justification = "OpcUaClientBridge implements IAsyncDisposable and disposes identity asynchronously.")]
    private UserIdentity? _identity;
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP002:Dispose member", Justification = "Disposed in DisposeIdentity via IAsyncDisposable.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP006:Implement IDisposable", Justification = "OpcUaClientBridge implements IAsyncDisposable and disposes identity certificate asynchronously.")]
    private System.Security.Cryptography.X509Certificates.X509Certificate2? _identityCertificate;
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP002:Dispose member", Justification = "Disposed in DisposeIdentity via IAsyncDisposable.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP006:Implement IDisposable", Justification = "OpcUaClientBridge implements IAsyncDisposable and disposes anonymous token asynchronously.")]
    private AnonymousIdentityToken? _anonymousToken;
    private byte[]? _credentialBytes;
    private static async Task<ApplicationConfiguration> CreateSecurityConfigurationAsync(OpcUaOptions options, CancellationToken ct)
    {
        var config = new ApplicationConfiguration
        {
            ApplicationName = "Kable.OpcUa.Client",
            ApplicationUri = Utils.Format("urn:{0}:Kable:OpcUaClient", System.Net.Dns.GetHostName()),
            ApplicationType = ApplicationType.Client,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                { StoreType = "Directory", StorePath = Path.Combine(options.PkiRootPath, "own"), SubjectName = "CN=KableOpcUaClient" },
                TrustedPeerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(options.PkiRootPath, "trusted") },
                TrustedIssuerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(options.PkiRootPath, "issuer") },
                RejectedCertificateStore = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(options.PkiRootPath, "rejected") },
                AutoAcceptUntrustedCertificates = options.AutoAcceptUntrustedCertificates
            },
            TransportConfigurations = new TransportConfigurationCollection(),
            TransportQuotas = new TransportQuotas { OperationTimeout = 15000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = checked((int)options.SessionTimeoutMs) }
        };
        await config.ValidateAsync(ApplicationType.Client, ct).ConfigureAwait(false);
        if (options.AutoAcceptUntrustedCertificates)
            config.CertificateValidator.CertificateValidation += (_, args) =>
                args.Accept = args.Error.StatusCode == StatusCodes.BadCertificateUntrusted;
        return config;
    }

    private async Task<EndpointDescription> SelectSecureEndpointAsync(ApplicationConfiguration config, CancellationToken ct)
    {
#pragma warning disable CS0618
        using var discovery = await DiscoveryClient.CreateAsync(config, new Uri(_endpointUrl),
            EndpointConfiguration.Create(config), DiagnosticsMasks.None, ct).ConfigureAwait(false);
#pragma warning restore CS0618
        var endpoints = await discovery.GetEndpointsAsync(null, ct).ConfigureAwait(false);
        var requestedScheme = new Uri(_endpointUrl).Scheme;
        var selected = endpoints.Where(endpoint => endpoint.SecurityMode == _security.SecurityMode &&
            string.Equals(endpoint.SecurityPolicyUri, _security.SecurityPolicyUri, StringComparison.Ordinal) &&
            string.Equals(new Uri(endpoint.EndpointUrl).Scheme, requestedScheme, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(endpoint => endpoint.SecurityLevel).FirstOrDefault();
        if (selected == null) throw new InvalidOperationException("Server does not offer the required OPC UA security mode and policy.");
        // Use the requested host, not an unauthenticated discovery-provided host, for certificate domain validation.
        var requested = new Uri(_endpointUrl);
        var address = new UriBuilder(selected.EndpointUrl) { Host = requested.Host, Port = requested.Port };
        selected.EndpointUrl = address.Uri.AbsoluteUri;
        return selected;
    }

    private UserIdentity CreateUserIdentity()
    {
        DisposeIdentity();
        if (_security.UserCertificate != null)
        {
            var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(_security.UserCertificate);
            try
            {
                var identity = new UserIdentity(cert);
                _identityCertificate?.Dispose();
                _identityCertificate = cert;
                return identity;
            }
            catch
            {
                cert.Dispose();
                throw;
            }
        }

        if (_security.UserName == null)
        {
            var token = new AnonymousIdentityToken();
            try
            {
                var identity = new UserIdentity(token);
                _anonymousToken?.Dispose();
                _anonymousToken = token;
                return identity;
            }
            catch
            {
                token.Dispose();
                throw;
            }
        }

        // The identity retains the password buffer through activation and possible SDK session reconnects.
        _credentialBytes = Encoding.UTF8.GetBytes(_security.Password ?? string.Empty);
        return new UserIdentity(_security.UserName, _credentialBytes);
    }

    private void DisposeIdentity()
    {
        Exception? firstError = null;
        try { _identity?.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { firstError = ex; }
        _identity = null;

        try { _identityCertificate?.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { firstError ??= ex; }
        _identityCertificate = null;

        try { _anonymousToken?.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { firstError ??= ex; }
        _anonymousToken = null;

        if (_credentialBytes != null)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(_credentialBytes);
            _credentialBytes = null;
        }

        if (firstError != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
    }
}
