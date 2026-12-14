namespace Kable.Hsms.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Kable.Hsms.Protocol;

internal sealed class MockHsmsEndpoint : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Task _acceptTask;
    private NetworkStream? _activeStream;
    private int _selectCount;
    private int _separateCount;
    private int _linktestRspReceivedCount;

    public int Port { get; }

    public byte SelectStatus { get; set; }

    public bool SuppressSelectResponse { get; set; }

    public bool SuppressLinktestResponse { get; set; }

    public TimeSpan ResponseDelay { get; set; } = TimeSpan.Zero;

    public int SelectCount => Volatile.Read(ref _selectCount);

    public int SeparateCount => Volatile.Read(ref _separateCount);

    public int LinktestRspReceivedCount => Volatile.Read(ref _linktestRspReceivedCount);

    public bool HasActiveClient => Volatile.Read(ref _activeStream) != null;

    public ConcurrentQueue<HsmsMessage> ReceivedMessages { get; } = new();

    public Func<HsmsMessage, MockHsmsEndpoint, Task>? OnDataMessage { get; set; }

    public MockHsmsEndpoint()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(AcceptLoopAsync);
    }

    public async Task SendAsync(HsmsMessage message, CancellationToken ct = default)
    {
        var stream = Volatile.Read(ref _activeStream)
            ?? throw new InvalidOperationException("No active client connected to MockHsmsEndpoint.");

        int length = HsmsHeader.HeaderSize + message.Body.Length;
        byte[] buffer = new byte[4 + length];
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(0, 4), (uint)length);
        message.Header.WriteTo(buffer.AsSpan(4, HsmsHeader.HeaderSize));
        if (!message.Body.IsEmpty)
        {
            message.Body.Span.CopyTo(buffer.AsSpan(4 + HsmsHeader.HeaderSize));
        }

        await _writeLock.WaitAsync(ct);
        try
        {
            await stream.WriteAsync(buffer, ct);
            await stream.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _ = Task.Run(() => HandleClientAsync(client, _cts.Token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException)
        {
            // Expected shutdown
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var tcp = client;
        tcp.NoDelay = true;
        using var stream = tcp.GetStream();
        Volatile.Write(ref _activeStream, stream);
        byte[] lenBuf = new byte[4];

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!await ReadExactAsync(stream, lenBuf, ct)) break;
                int length = (int)BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
                byte[] frame = new byte[length];
                if (!await ReadExactAsync(stream, frame, ct)) break;

                var header = HsmsHeader.ReadFrom(frame.AsSpan(0, HsmsHeader.HeaderSize));
                ReadOnlyMemory<byte> body = length > HsmsHeader.HeaderSize
                    ? frame.AsMemory(HsmsHeader.HeaderSize)
                    : ReadOnlyMemory<byte>.Empty;
                var msg = new HsmsMessage(header, body);
                ReceivedMessages.Enqueue(msg);

                await DispatchAsync(msg, ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
        {
            // Expected disconnect/shutdown
        }
        finally
        {
            Interlocked.CompareExchange(ref _activeStream, null, stream);
        }
    }

    private async Task DispatchAsync(HsmsMessage msg, CancellationToken ct)
    {
        if (ResponseDelay > TimeSpan.Zero)
        {
            await Task.Delay(ResponseDelay, ct);
        }

        switch (msg.Header.SType)
        {
            case HsmsSType.SelectReq:
                Interlocked.Increment(ref _selectCount);
                if (!SuppressSelectResponse)
                {
                    await SendAsync(HsmsMessage.CreateSelectResponse(msg.Header.SystemBytes, SelectStatus, msg.Header.SessionId), ct);
                }
                break;

            case HsmsSType.DeselectReq:
                await SendAsync(HsmsMessage.CreateDeselectResponse(msg.Header.SystemBytes, 0, msg.Header.SessionId), ct);
                break;

            case HsmsSType.LinktestReq:
                if (!SuppressLinktestResponse)
                {
                    await SendAsync(HsmsMessage.CreateLinktestResponse(msg.Header.SystemBytes, msg.Header.SessionId), ct);
                }
                break;

            case HsmsSType.LinktestRsp:
                Interlocked.Increment(ref _linktestRspReceivedCount);
                break;

            case HsmsSType.SeparateReq:
                Interlocked.Increment(ref _separateCount);
                break;

            case HsmsSType.DataMessage:
                if (OnDataMessage != null)
                {
                    await OnDataMessage(msg, this);
                }
                else if (msg.Header.WBit)
                {
                    var reply = HsmsMessage.CreateData(
                        msg.Header.SessionId,
                        msg.Header.Stream,
                        unchecked((byte)(msg.Header.Function + 1)),
                        replyExpected: false,
                        msg.Header.SystemBytes,
                        msg.Body);
                    await SendAsync(reply, ct);
                }
                break;
        }
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _listener.Stop();
        try
        {
            await _acceptTask;
        }
        catch (OperationCanceledException)
        {
            // Expected shutdown
        }
        _writeLock.Dispose();
        _cts.Dispose();
    }
}
