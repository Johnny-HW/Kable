using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Kable.Comparison.Modbus;

public sealed class MockModbusTcpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private readonly Task _accept;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public MockModbusTcpServer()
    {
        _listener.Start();
        _accept = AcceptAsync();
    }

    public static ushort ExpectedRegister(ushort startAddress, int index) =>
        unchecked((ushort)(((startAddress + index) * 31) + 0x1234));

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                client.NoDelay = true;
                _connections.Add(ServeAsync(client));
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            var stream = client.GetStream();
            byte[] header = new byte[6];
            byte[] pduBuffer = new byte[260];
            byte[] responseBuffer = new byte[260];

            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(header.AsMemory(0, 6), _stop.Token);
                    ushort transId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
                    ushort protoId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2));
                    ushort length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));

                    if (protoId != 0 || length < 2 || length > pduBuffer.Length)
                    {
                        break;
                    }

                    await stream.ReadExactlyAsync(pduBuffer.AsMemory(0, length), _stop.Token);
                    byte unitId = pduBuffer[0];
                    byte fc = pduBuffer[1];

                    int responseLen = BuildResponse(transId, unitId, fc, pduBuffer.AsSpan(2, length - 2), responseBuffer);
                    await stream.WriteAsync(responseBuffer.AsMemory(0, responseLen), _stop.Token);
                }
            }
            catch (EndOfStreamException) { }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (IOException) when (_stop.IsCancellationRequested) { }
        }
    }

    private static int BuildResponse(
        ushort transId,
        byte unitId,
        byte fc,
        ReadOnlySpan<byte> body,
        byte[] response)
    {
        if (fc != 0x03 || body.Length < 4)
        {
            return WriteException(transId, unitId, fc, 0x01, response);
        }

        ushort startAddress = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(0, 2));
        ushort quantity = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(2, 2));
        if (quantity < 1 || quantity > 125)
        {
            return WriteException(transId, unitId, fc, 0x03, response);
        }

        int byteCount = quantity * 2;
        ushort mbapLength = (ushort)(3 + byteCount);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(0, 2), transId);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(4, 2), mbapLength);
        response[6] = unitId;
        response[7] = 0x03;
        response[8] = (byte)byteCount;

        for (int i = 0; i < quantity; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(
                response.AsSpan(9 + (i * 2), 2),
                ExpectedRegister(startAddress, i));
        }

        return 6 + mbapLength;
    }

    private static int WriteException(ushort transId, byte unitId, byte fc, byte code, byte[] response)
    {
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(0, 2), transId);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(4, 2), 3);
        response[6] = unitId;
        response[7] = (byte)(fc | 0x80);
        response[8] = code;
        return 9;
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            await _accept;
            await Task.WhenAll(_connections);
        }
        finally
        {
            _stop.Dispose();
        }
    }
}
