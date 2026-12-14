namespace Kable.OpcUa.Tests.Security;

using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using Common.Testing.IO;
using Common.Testing.Traits;
using Kable.OpcUa.Tests.Subscriptions;
using Opc.Ua;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class OpcUaSecurityTests
{
    [Fact]
    public void Options_DefaultsAndCredentials_EnforceSecureChannel()
    {
        var options = new OpcUaOptions();
        options.SecurityMode.ShouldBe(MessageSecurityMode.SignAndEncrypt);
        options.AutoAcceptUntrustedCertificates.ShouldBeFalse();
        Should.Throw<ArgumentException>(() => new OpcUaClientBridge(new OpcUaOptions
        { SecurityMode = MessageSecurityMode.None, SecurityPolicyUri = SecurityPolicies.None, UserName = "operator", Password = "test-only-password" }));
    }

    [Fact]
    public async Task ConnectAsync_SecureOptions_NeverDowngradesToUnsecuredServer()
    {
        await using var server = await LocalOpcUaServer.OpenAsync();
        using var pkiScope = new TempDirectoryScope("Kable-OpcUa-Clients");
        await using var bridge = new OpcUaClientBridge(Options(server, pkiScope));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Should.ThrowAsync<InvalidOperationException>(() => bridge.ConnectAsync(timeout.Token));
        bridge.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public async Task ConnectAsync_UntrustedVsExplicitTrust_EnforcesEncryptedSession()
    {
        await using var server = await LocalOpcUaServer.OpenAsync(secure: true);
        using var pkiScope = new TempDirectoryScope("Kable-OpcUa-Clients");
        var options = Options(server, pkiScope);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await using (var rejected = new OpcUaClientBridge(options))
        {
            var error = await Should.ThrowAsync<ServiceResultException>(() => rejected.ConnectAsync(timeout.Token));
            error.StatusCode.ShouldNotBe(StatusCodes.Good);
            rejected.IsConnected.ShouldBeFalse();
        }
        Trust(options, server.Certificate);
        await using var accepted = new OpcUaClientBridge(options);
        await accepted.ConnectAsync(timeout.Token);
        (await accepted.ReadNodeValueAsync(server.Node, timeout.Token)).Value.ShouldBe(1);
    }

    [Theory]
    [InlineData("host")]
    [InlineData("expired")]
    public async Task AutoAcceptUntrustedCertificates_InvalidHostOrExpired_StillRejectsCertificate(string errorKind)
    {
        await using var server = await LocalOpcUaServer.OpenAsync(secure: true, certificateError: errorKind);
        using var pkiScope = new TempDirectoryScope("Kable-OpcUa-Clients");
        var options = Options(server, pkiScope);
        options.AutoAcceptUntrustedCertificates = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var bridge = new OpcUaClientBridge(options);
        await Should.ThrowAsync<ServiceResultException>(() => bridge.ConnectAsync(timeout.Token));
        bridge.IsConnected.ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectAsync_SecureUserAuthentication_UsesConfiguredIdentity(bool certificateIdentity)
    {
        await using var server = await LocalOpcUaServer.OpenAsync(secure: true, requireUser: true);
        using var pkiScope = new TempDirectoryScope("Kable-OpcUa-Clients");
        var options = Options(server, pkiScope);
        Trust(options, server.Certificate);
        if (certificateIdentity) options.UserCertificate = server.Certificate;
        else { options.UserName = "operator"; options.Password = "test-only-password"; }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var bridge = new OpcUaClientBridge(options);
        await bridge.ConnectAsync(timeout.Token);
        bridge.IsConnected.ShouldBeTrue();
        if (!certificateIdentity)
        {
            options.Password = "wrong-test-password";
            await using var invalid = new OpcUaClientBridge(options);
            await Should.ThrowAsync<ServiceResultException>(() => invalid.ConnectAsync(timeout.Token));
        }
    }

    [Fact]
    public async Task DisposeAsync_OwnedIdentityCertificate_PreservesCallerCertificate()
    {
        await using var server = await LocalOpcUaServer.OpenAsync(secure: true, requireUser: true);
        using var pkiScope = new TempDirectoryScope("Kable-OpcUa-Clients");
        var options = Options(server, pkiScope);
        Trust(options, server.Certificate);
        options.UserCertificate = server.Certificate;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var bridge = new OpcUaClientBridge(options);
        await bridge.ConnectAsync(timeout.Token);

        var certField = typeof(OpcUaClientBridge).GetField("_identityCertificate", BindingFlags.Instance | BindingFlags.NonPublic);
        var identityField = typeof(OpcUaClientBridge).GetField("_identity", BindingFlags.Instance | BindingFlags.NonPublic);
        certField.ShouldNotBeNull();
        identityField.ShouldNotBeNull();

        var ownedCert = certField.GetValue(bridge).ShouldBeOfType<X509Certificate2>();
        ownedCert.ShouldNotBeSameAs(server.Certificate);

        await bridge.DisposeAsync();

        certField.GetValue(bridge).ShouldBeNull();
        identityField.GetValue(bridge).ShouldBeNull();
        ownedCert.Handle.ShouldBe(IntPtr.Zero);
        server.Certificate.Handle.ShouldNotBe(IntPtr.Zero);
        server.Certificate.HasPrivateKey.ShouldBeTrue();
    }

    private static OpcUaOptions Options(LocalOpcUaServer server, TempDirectoryScope pkiScope) => new()
    { EndpointUrl = server.Endpoint, PkiRootPath = pkiScope.DirectoryPath };

    private static void Trust(OpcUaOptions options, X509Certificate2 certificate)
    {
        string directory = Path.Combine(options.PkiRootPath, "trusted", "certs");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, certificate.Thumbprint + ".der"), certificate.Export(X509ContentType.Cert));
    }
}
