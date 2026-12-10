namespace Kable.S7.Tests;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Kable.S7.Codecs;
using Kable.S7.Protocol;

internal sealed partial class MockS7Server : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<ushort, byte[]> _dataBlocks = new();
    private readonly ConcurrentDictionary<(S7Area Area, ushort Db), S7ReturnCode> _injectedReturnCodes = new();
    private readonly ConcurrentBag<TcpClient> _activeClients = [];
    private readonly byte[] _inputs = new byte[4096];
    private readonly byte[] _outputs = new byte[4096];
    private readonly byte[] _flags = new byte[4096];
    private readonly S7Codec _codec = new();
    private readonly Task _acceptTask;

    private int _cotpConnectCount;
    private int _setupCommCount;
    private int _readRequestCount;
    private int _writeRequestCount;
    private int _lastLocalTsap;
    private int _lastRemoteTsap;
    private int _currentInFlight;
    private int _maxObservedConcurrentRequests;
    private (byte ErrorClass, byte ErrorCode)? _injectedHeaderError;

    public int Port { get; }
    public int CotpConnectCount => Volatile.Read(ref _cotpConnectCount);
    public int SetupCommCount => Volatile.Read(ref _setupCommCount);
    public int ReadRequestCount => Volatile.Read(ref _readRequestCount);
    public int WriteRequestCount => Volatile.Read(ref _writeRequestCount);
    public int MaxObservedConcurrentRequests => Volatile.Read(ref _maxObservedConcurrentRequests);
    public ushort LastLocalTsap => (ushort)Volatile.Read(ref _lastLocalTsap);
    public ushort LastRemoteTsap => (ushort)Volatile.Read(ref _lastRemoteTsap);
    public ushort ServerMaxPduSize { get; set; } = S7ProtocolConstants.DefaultPduSize;
    public ushort ServerMaxAmqCalling { get; set; } = ushort.MaxValue;
    public TimeSpan ResponseDelay { get; set; } = TimeSpan.Zero;

    public MockS7Server()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(AcceptLoopAsync);
    }

    public void InjectReturnCode(S7Area area, ushort dbNumber, S7ReturnCode code)
        => _injectedReturnCodes[(area, area == S7Area.DataBlock ? dbNumber : (ushort)0)] = code;

    public void InjectHeaderError(byte errorClass, byte errorCode)
        => _injectedHeaderError = (errorClass, errorCode);

    public byte[] GetAreaMemory(S7Area area, ushort dbNumber = 0)
        => ResolveAreaBuffer(area, dbNumber);

    public void DropAllClients()
    {
        while (_activeClients.TryTake(out var client))
        {
            try
            {
                client.Close();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _activeClients.Add(client);
                _ = Task.Run(() => HandleClientAsync(client, _cts.Token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException)
        {
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var tcp = client;
        tcp.NoDelay = true;
        using var stream = tcp.GetStream();
        byte[] tpktHeader = new byte[S7ProtocolConstants.TpktHeaderSize];
        var writer = new ArrayBufferWriter<byte>();

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!await ReadExactAsync(stream, tpktHeader, ct)) break;
                int totalLen = BinaryPrimitives.ReadUInt16BigEndian(tpktHeader.AsSpan(2, 2));
                if (totalLen < S7ProtocolConstants.TpktHeaderSize) break;

                byte[] packet = new byte[totalLen];
                tpktHeader.CopyTo(packet, 0);
                if (totalLen > S7ProtocolConstants.TpktHeaderSize &&
                    !await ReadExactAsync(stream, packet.AsMemory(S7ProtocolConstants.TpktHeaderSize), ct))
                {
                    break;
                }

                var seq = new ReadOnlySequence<byte>(packet);
                if (!_codec.TryDecode(ref seq, out var request)) break;

                int inFlight = Interlocked.Increment(ref _currentInFlight);
                UpdateMaxConcurrent(inFlight);
                S7Frame reply;
                try
                {
                    if (ResponseDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(ResponseDelay, ct);
                    }

                    reply = DispatchFrame(request);
                }
                finally
                {
                    Interlocked.Decrement(ref _currentInFlight);
                }

                writer.Clear();
                _codec.Encode(reply, writer);
                await stream.WriteAsync(writer.WrittenMemory, ct);
                await stream.FlushAsync(ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException)
        {
        }
    }

    private void UpdateMaxConcurrent(int current)
    {
        while (true)
        {
            int observed = Volatile.Read(ref _maxObservedConcurrentRequests);
            if (current <= observed)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _maxObservedConcurrentRequests, current, observed) == observed)
            {
                return;
            }
        }
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, Memory<byte> dest, CancellationToken ct)
    {
        int readTotal = 0;
        while (readTotal < dest.Length)
        {
            int n = await stream.ReadAsync(dest.Slice(readTotal), ct);
            if (n == 0) return false;
            readTotal += n;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _listener.Stop();
        DropAllClients();
        try { await _acceptTask; }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException) { }
        _cts.Dispose();
    }
}
