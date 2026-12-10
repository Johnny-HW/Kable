namespace Kable.Transports;

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Core.Transports;

public sealed class TcpConnectionContext : IConnectionContext
{
    private readonly Socket _socket;
    private readonly StreamConnectionLifetime _lifetime;

    public string ConnectionId { get; }
    public string EndpointDescription { get; }
    public PipeReader Input { get; }
    public PipeWriter Output { get; }
    public CancellationToken ConnectionClosed => _lifetime.Closed;

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP001:Dispose created", Justification = "Ownership of NetworkStream transfers to StreamConnectionLifetime; disposed on constructor failure.")]
    public TcpConnectionContext(Socket socket)
    {
        _socket = socket;
        ConnectionId = Guid.NewGuid().ToString("N");
        EndpointDescription = socket.RemoteEndPoint?.ToString() ?? "TCP Unknown";

        var stream = new NetworkStream(socket, ownsSocket: false);
        try
        {
            Input = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
            Output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
            _lifetime = new StreamConnectionLifetime(stream, Input, Output, _socket.Dispose);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public void Abort(string reason) => _lifetime.Abort();
    public ValueTask DisposeAsync() => _lifetime.DisposeAsync();

}

public sealed class TcpConnectionFactory : IConnectionFactory
{
    private readonly string _host;
    private readonly int _port;
    private readonly TcpTransportOptions _options;

    public TcpConnectionFactory(string host, int port, int connectTimeoutMs = 0)
        : this(host, port, new TcpTransportOptions
        {
            ConnectTimeout = connectTimeoutMs > 0 ? TimeSpan.FromMilliseconds(connectTimeoutMs) : TimeSpan.Zero
        })
    {
    }

    public TcpConnectionFactory(string host, int port, TcpTransportOptions options)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("Host must not be empty.", nameof(host));
        }

        if (options is null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        _host = host;
        _port = port;
        _options = options.Snapshot();
    }

    public async ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        int connectTimeoutMs = GetConnectTimeoutMs();
        if (connectTimeoutMs <= 0)
        {
            return await ConnectOnceAsync(ct).ConfigureAwait(false);
        }

        using var timeoutCts = new CancellationTokenSource(connectTimeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            return await ConnectOnceAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"TCP connection to {_host}:{_port} timed out after {connectTimeoutMs}ms.");
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP001:Dispose created", Justification = "Ownership of connected Socket transfers to TcpConnectionContext; disposed on error.")]
    private async ValueTask<IConnectionContext> ConnectOnceAsync(CancellationToken ct)
    {
        var socket = _options.AddressFamily is { } addressFamily
            ? new Socket(addressFamily, SocketType.Stream, ProtocolType.Tcp)
            : new Socket(SocketType.Stream, ProtocolType.Tcp);

        try
        {
            _options.ApplyTo(socket);
#if NETSTANDARD2_0
            await ConnectNetStandardAsync(socket, ct).ConfigureAwait(false);
#else
            await socket.ConnectAsync(_host, _port, ct).ConfigureAwait(false);
#endif
            return new TcpConnectionContext(socket);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TcpConnectionFactory] ConnectAsync failed: {ex.Message}");
            socket.Dispose();
            throw;
        }
    }

#if NETSTANDARD2_0
    private async Task ConnectNetStandardAsync(Socket socket, CancellationToken effectiveCt)
    {
        var connectTask = Task.Factory.FromAsync(
            socket.BeginConnect(_host, _port, null, null),
            socket.EndConnect);

        if (effectiveCt.CanBeCanceled)
        {
            using (effectiveCt.Register(() => { try { socket.Dispose(); } catch (ObjectDisposedException) { } }))
            {
                await connectTask.ConfigureAwait(false);
            }
        }
        else
        {
            await connectTask.ConfigureAwait(false);
        }
    }
#endif

    private int GetConnectTimeoutMs() => _options.ConnectTimeout > TimeSpan.Zero
        ? (int)Math.Min(int.MaxValue, Math.Ceiling(_options.ConnectTimeout.TotalMilliseconds))
        : 0;
}
