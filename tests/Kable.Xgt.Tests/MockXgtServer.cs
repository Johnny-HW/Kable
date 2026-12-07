namespace Kable.Xgt.Tests;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Kable.Xgt.Protocol;

internal sealed class MockXgtServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly MockXgtMemoryStore _store = new();
    private readonly ConcurrentBag<TcpClient> _clients = [];
    private readonly Task _acceptTask;

    public int Port { get; }
    public List<ushort> ReceivedInvokeIds { get; } = [];

    public TimeSpan ResponseDelay
    {
        get => _store.DefaultDelay;
        set => _store.DefaultDelay = value;
    }

    public MockXgtServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(AcceptLoopAsync);
    }

    public void InjectError(string variable, ushort errorStatus, ushort errorCode)
        => _store.InjectError(variable, errorStatus, errorCode);

    public void SetVariableDelay(string variable, TimeSpan delay)
        => _store.SetVariableDelay(variable, delay);

    public void CloseAllClients()
    {
        while (_clients.TryTake(out var client))
        {
            client.Dispose();
        }
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token);
                _clients.Add(client);
                _ = Task.Run(() => HandleClientAsync(client, _cts.Token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException)
        {
            // Expected on server shutdown
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var tcp = client;
        tcp.NoDelay = true;
        using NetworkStream stream = tcp.GetStream();
        using var writeGate = new SemaphoreSlim(1, 1);
        byte[] headerBuf = new byte[XgtProtocolConstants.HeaderSize];
        var inFlight = new List<Task>();

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!await ReadExactAsync(stream, headerBuf, ct)) break;
                var reqHeader = XgtHeader.ReadFrom(headerBuf);
                byte[] payload = reqHeader.Length == 0 ? [] : new byte[reqHeader.Length];
                if (reqHeader.Length > 0 && !await ReadExactAsync(stream, payload, ct)) break;

                lock (ReceivedInvokeIds)
                {
                    ReceivedInvokeIds.Add(reqHeader.InvokeId);
                }

                inFlight.Add(ProcessAndReplyAsync(reqHeader, payload, stream, writeGate, ct));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Expected on client disconnect or server shutdown
        }
        finally
        {
            await Task.WhenAll(inFlight);
        }
    }

    private async Task ProcessAndReplyAsync(
        XgtHeader reqHeader,
        byte[] payload,
        NetworkStream stream,
        SemaphoreSlim writeGate,
        CancellationToken ct)
    {
        try
        {
            (byte[] replyPayload, TimeSpan delay) = _store.Dispatch(payload);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, ct);
            }

            var rspHeader = new XgtHeader(
                PlcInfo: reqHeader.PlcInfo,
                CpuInfo: reqHeader.CpuInfo,
                Source: XgtSourceOfFrame.PlcToClient,
                InvokeId: reqHeader.InvokeId,
                Length: (ushort)replyPayload.Length,
                FEnetPosition: reqHeader.FEnetPosition,
                Bcc: 0);

            byte[] outBytes = new byte[XgtProtocolConstants.HeaderSize + replyPayload.Length];
            rspHeader.WriteTo(outBytes.AsSpan(0, XgtProtocolConstants.HeaderSize));
            replyPayload.CopyTo(outBytes.AsSpan(XgtProtocolConstants.HeaderSize));

            await writeGate.WaitAsync(ct);
            try
            {
                await stream.WriteAsync(outBytes, ct);
                await stream.FlushAsync(ct);
            }
            finally
            {
                writeGate.Release();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Expected if connection closes while delayed response is pending
        }
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int readTotal = 0;
        while (readTotal < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(readTotal), ct);
            if (n == 0) return false;
            readTotal += n;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        CloseAllClients();
        try { await _acceptTask; }
        catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
