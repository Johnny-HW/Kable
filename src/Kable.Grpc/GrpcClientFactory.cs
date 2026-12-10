namespace Kable.Grpc;

using System;
using System.Threading;
using System.Threading.Tasks;
using global::Grpc.Net.Client;
using global::Kable.Core;
using Kable.Grpc.Protos;

/// <summary>
/// 원격 gRPC 엔드포인트에 접속하여 StreamTunnel을 열고 IConnectionContext를 반환하는 클라이언트 팩토리
/// </summary>
public sealed class GrpcClientFactory : IConnectionFactory
{
    private readonly string _serverAddress;
    private readonly GrpcChannelOptions? _channelOptions;

    public GrpcClientFactory(string serverAddress, GrpcChannelOptions? channelOptions = null)
    {
        _serverAddress = serverAddress ?? throw new ArgumentNullException(nameof(serverAddress));
        _channelOptions = channelOptions;
    }

    public ValueTask<IConnectionContext> ConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return new ValueTask<IConnectionContext>(CreateConnectionContext());
    }

    private IConnectionContext CreateConnectionContext()
    {
        ChannelCallScope? scope = new(_serverAddress, _channelOptions);
        try
        {
            var context = new GrpcConnectionContext(
                scope.Call.ResponseStream,
                scope.Call.RequestStream,
                $"grpc://{_serverAddress}",
                scope);
            scope = null;
            return context;
        }
        finally
        {
            scope?.Dispose();
        }
    }

    private sealed class ChannelCallScope : IDisposable
    {
        private readonly GrpcChannel _channel;
        private readonly global::Grpc.Core.AsyncDuplexStreamingCall<KablePacket, KablePacket> _call;

        public global::Grpc.Core.AsyncDuplexStreamingCall<KablePacket, KablePacket> Call => _call;

        public ChannelCallScope(string serverAddress, GrpcChannelOptions? channelOptions)
        {
            _channel = channelOptions != null
                ? GrpcChannel.ForAddress(serverAddress, channelOptions)
                : GrpcChannel.ForAddress(serverAddress);

            try
            {
                var client = new KableTransportService.KableTransportServiceClient(_channel);
                // Stream lifetime is owned by GrpcConnectionContext/ChannelCallScope, not the transient connect token.
                _call = client.StreamTunnel(cancellationToken: CancellationToken.None);
            }
            catch
            {
                _channel.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                _call.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Debug.WriteLine($"[GrpcClientFactory] Call dispose error: {ex.Message}");
            }

            try
            {
                _channel.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Debug.WriteLine($"[GrpcClientFactory] Channel dispose error: {ex.Message}");
            }
        }
    }
}
