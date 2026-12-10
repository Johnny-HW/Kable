namespace Kable.Transports.Tls;

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Core.Transports;

/// <summary>Owns the accepted/connected TCP client and authenticated stream, but not certificates.</summary>
public sealed class TlsConnectionContext : IConnectionContext
{
    private readonly TcpClient _client;
    private readonly StreamConnectionLifetime _lifetime;

    public string ConnectionId { get; } = Guid.NewGuid().ToString("N");
    public string EndpointDescription { get; }
    public PipeReader Input { get; }
    public PipeWriter Output { get; }
    public CancellationToken ConnectionClosed => _lifetime.Closed;

    internal TlsConnectionContext(TcpClient client, SslStream stream)
    {
        _client = client;
        EndpointDescription = "TLS " + client.Client.RemoteEndPoint;
        Input = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        Output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        _lifetime = new StreamConnectionLifetime(stream, Input, Output, _client.Dispose);
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP001:Dispose created", Justification = "Ownership of NetworkStream and SslStream transfers to TlsConnectionContext; disposed on handshake failure.")]
    public static async Task<TlsConnectionContext> AcceptAsync(TcpClient client, TlsServerOptions options, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var networkStream = client.GetStream();
        SslStream? stream = null;
        try
        {
            stream = new SslStream(networkStream, false, options.RemoteCertificateValidation);
#if NETSTANDARD2_0
            using (ct.Register(client.Dispose))
#else
            await using (ct.Register(client.Dispose).ConfigureAwait(false))
#endif
            {
#if NETSTANDARD2_0
                await stream.AuthenticateAsServerAsync(options.Certificate, options.RequireClientCertificate,
                    options.Protocols, options.CheckCertificateRevocation).ConfigureAwait(false);
#else
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = options.Certificate, ClientCertificateRequired = options.RequireClientCertificate,
                    EnabledSslProtocols = options.Protocols,
                    CertificateRevocationCheckMode = options.CheckCertificateRevocation
                        ? System.Security.Cryptography.X509Certificates.X509RevocationMode.Online
                        : System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
                }, ct).ConfigureAwait(false);
#endif
            }
            ct.ThrowIfCancellationRequested();
            return new(client, stream);
        }
        catch (Exception ex)
        {
            if (stream != null)
            {
#if !NETSTANDARD2_0
                await stream.DisposeAsync().ConfigureAwait(false);
#else
                stream.Dispose();
#endif
            }
            else
            {
#if !NETSTANDARD2_0
                await networkStream.DisposeAsync().ConfigureAwait(false);
#else
                networkStream.Dispose();
#endif
            }
            if (ex is OperationCanceledException || ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }
            System.Diagnostics.Debug.WriteLine($"[TlsConnectionContext] Handshake failed: {ex.Message}");
            throw;
        }
    }

    public void Abort(string reason) => _lifetime.Abort();
    public ValueTask DisposeAsync() => _lifetime.DisposeAsync();
}
