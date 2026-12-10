namespace Kable.Transports.Tls;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

public sealed class TlsTcpConnectionFactory : IConnectionFactory
{
    private readonly string _host;
    private readonly int _port;
    private readonly TlsClientOptions _options;
    private readonly int _timeoutMs;
    public TlsTcpConnectionFactory(string host, int port, TlsClientOptions options, int connectTimeoutMs = 5000)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Host is required.", nameof(host));
        if (options == null || string.IsNullOrWhiteSpace(options.TargetHost)) throw new ArgumentException("TLS target host is required.", nameof(options));
        if (connectTimeoutMs <= 0) throw new ArgumentOutOfRangeException(nameof(connectTimeoutMs));
        _host = host; _port = port; _options = options; _timeoutMs = connectTimeoutMs;
    }

    public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        using var deadline = new CancellationTokenSource(_timeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        var token = linked.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            return await ConnectAndAuthenticateAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (token.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("TCP/TLS connection or handshake timed out.", ex);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TlsTcpConnectionFactory] ConnectAsync failed: {ex.Message}");
            throw;
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP001:Dispose created", Justification = "Ownership of TcpClient, NetworkStream, and SslStream transfers to TlsConnectionContext; disposed on failure.")]
    private async Task<TlsConnectionContext> ConnectAndAuthenticateAsync(CancellationToken token)
    {
        var client = new TcpClient { NoDelay = true };
        NetworkStream? networkStream = null;
        SslStream? stream = null;
        try
        {
#if NETSTANDARD2_0
            using (token.Register(client.Dispose))
            {
                await client.ConnectAsync(_host, _port).ConfigureAwait(false);
                networkStream = client.GetStream();
                stream = new SslStream(networkStream, false, _options.RemoteCertificateValidation);
                await stream.AuthenticateAsClientAsync(_options.TargetHost, _options.ClientCertificates,
                    _options.Protocols, _options.CheckCertificateRevocation).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return new TlsConnectionContext(client, stream);
            }
#else
            await using (token.Register(client.Dispose).ConfigureAwait(false))
            {
                await client.ConnectAsync(_host, _port, token).ConfigureAwait(false);
                networkStream = client.GetStream();
                stream = new SslStream(networkStream, false, _options.RemoteCertificateValidation);
                await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = _options.TargetHost, ClientCertificates = _options.ClientCertificates,
                    EnabledSslProtocols = _options.Protocols,
                    CertificateRevocationCheckMode = _options.CheckCertificateRevocation ? X509RevocationMode.Online : X509RevocationMode.NoCheck
                }, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return new TlsConnectionContext(client, stream);
            }
#endif
        }
        catch
        {
            try
            {
                if (stream != null)
                {
#if !NETSTANDARD2_0
                    await stream.DisposeAsync().ConfigureAwait(false);
#else
                    stream.Dispose();
#endif
                }
                else if (networkStream != null)
                {
#if !NETSTANDARD2_0
                    await networkStream.DisposeAsync().ConfigureAwait(false);
#else
                    networkStream.Dispose();
#endif
                }
            }
            finally
            {
                client.Dispose();
            }
            throw;
        }
    }
}
