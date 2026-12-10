namespace Kable.EtherNetIp.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kable.EtherNetIp.Protocol;

internal sealed partial class MockEtherNetIpServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<ushort, byte[]> _assemblies = new();
    private readonly ConcurrentDictionary<(ushort ClassId, ushort InstanceId), (byte Status, ushort[] Additional)> _injectedErrors = new();
    private readonly ConcurrentDictionary<string, (ushort DataType, byte[] Value)> _tags = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Tag, uint Offset), byte[]> _fragWriteBuffers = new();
    private readonly Task _acceptTask;
    private uint _nextSessionHandle = 0x1000_0000;
    private int _unregisterCount;
    private int _unconnectedSendCount;
    private int _fragmentedReadCount;
    private int _fragmentedWriteCount;
    private int _forwardOpenCount;
    private int _largeForwardOpenCount;
    private int _forwardCloseCount;
    private int _sendUnitDataCount;

    public int Port { get; }
    public int UnregisterCount => Volatile.Read(ref _unregisterCount);
    public int UnconnectedSendCount => Volatile.Read(ref _unconnectedSendCount);
    public int FragmentedReadCount => Volatile.Read(ref _fragmentedReadCount);
    public int FragmentedWriteCount => Volatile.Read(ref _fragmentedWriteCount);
    public int ForwardOpenCount => Volatile.Read(ref _forwardOpenCount);
    public int LargeForwardOpenCount => Volatile.Read(ref _largeForwardOpenCount);
    public int ForwardCloseCount => Volatile.Read(ref _forwardCloseCount);
    public int SendUnitDataCount => Volatile.Read(ref _sendUnitDataCount);
    public int MaxTagFragmentBytes { get; set; } = 512;
    public TimeSpan ResponseDelay { get; set; } = TimeSpan.Zero;
    public EtherNetIpIdentity Identity { get; set; } = new(
        VendorId: 0x1234, DeviceType: 0x000C, ProductCode: 0x0056,
        RevisionMajor: 2, RevisionMinor: 4, Status: 0x0030,
        SerialNumber: 0xAABBCCDD, ProductName: "Generic-EIP-Adapter", State: 0x03);

    public MockEtherNetIpServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptTask = Task.Run(AcceptLoopAsync);
    }

    public void SetAssembly(ushort instanceId, byte[] data) => _assemblies[instanceId] = (byte[])data.Clone();

    public void InjectCipError(ushort classId, ushort instanceId, byte generalStatus, params ushort[] additionalStatus)
        => _injectedErrors[(classId, instanceId)] = (generalStatus, additionalStatus);

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, _cts.Token));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException) { }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var tcp = client;
        tcp.NoDelay = true;
        using var stream = tcp.GetStream();
        byte[] headerBuf = new byte[EipEncapsulationHeader.HeaderSize];

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!await ReadExactAsync(stream, headerBuf, ct).ConfigureAwait(false)) break;
                var header = EipEncapsulationHeader.ReadFrom(headerBuf);
                byte[] payload = header.Length == 0 ? [] : new byte[header.Length];
                if (header.Length > 0 && !await ReadExactAsync(stream, payload, ct).ConfigureAwait(false)) break;

                if (ResponseDelay > TimeSpan.Zero)
                {
                    await Task.Delay(ResponseDelay, ct).ConfigureAwait(false);
                }

                var reply = DispatchRequest(header, payload);
                if (reply == null) continue;

                byte[] outBytes = new byte[EipEncapsulationHeader.HeaderSize + reply.Payload.Length];
                reply.Header.WriteTo(outBytes.AsSpan(0, EipEncapsulationHeader.HeaderSize));
                reply.Payload.Span.CopyTo(outBytes.AsSpan(EipEncapsulationHeader.HeaderSize));
                await stream.WriteAsync(outBytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
    }

    private EipFrame? DispatchRequest(EipEncapsulationHeader header, ReadOnlySpan<byte> payload)
    {
        switch (header.Command)
        {
            case EipCommand.RegisterSession:
                uint handle = unchecked((uint)Interlocked.Increment(ref _nextSessionHandle));
                return new EipFrame(header with { Length = 4, SessionHandle = handle, Status = 0 }, new byte[] { 0x01, 0x00, 0x00, 0x00 });

            case EipCommand.UnregisterSession:
                Interlocked.Increment(ref _unregisterCount);
                return null;

            case EipCommand.ListIdentity:
                byte[] listPayload = BuildListIdentityResponse();
                return new EipFrame(header with { Length = (ushort)listPayload.Length, Status = 0 }, listPayload);

            case EipCommand.SendRRData:
                byte[] rrPayload = CipProtocol.BuildSendRRDataPayload(HandleSendRRData(payload));
                return new EipFrame(header with { Length = (ushort)rrPayload.Length, Status = 0 }, rrPayload);

            case EipCommand.SendUnitData:
                byte[] unitPayload = HandleSendUnitData(payload);
                return new EipFrame(header with { Length = (ushort)unitPayload.Length, Status = 0 }, unitPayload);

            default:
                return new EipFrame(header with { Length = 0, Status = 0x0000_0001 }, ReadOnlyMemory<byte>.Empty);
        }
    }

    private byte[] HandleSendRRData(ReadOnlySpan<byte> encapData)
    {
        ushort itemCount = BinaryPrimitives.ReadUInt16LittleEndian(encapData.Slice(6, 2));
        int offset = 8;
        for (int i = 0; i < itemCount; i++)
        {
            var type = (CipCpfItemType)BinaryPrimitives.ReadUInt16LittleEndian(encapData.Slice(offset, 2));
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(encapData.Slice(offset + 2, 2));
            offset += 4;
            if (type == CipCpfItemType.UnconnectedData)
            {
                return HandleCipRequest(encapData.Slice(offset, len));
            }
            offset += len;
        }
        return BuildCipError(0x00, 0x08, []);
    }

    private byte[] HandleCipRequest(ReadOnlySpan<byte> cip)
    {
        byte service = cip[0];
        int pathBytes = cip[1] * 2;
        var epath = cip.Slice(2, pathBytes);
        var data = cip.Slice(2 + pathBytes);

        if (epath.Length > 0 && epath[0] == CipSymbolicTagCodec.SegmentExtendedSymbol)
        {
            return HandleSymbolicTagCip(service, epath, data);
        }

        ParseEpath(epath, out ushort classId, out ushort instanceId, out ushort attributeId);

        if (_injectedErrors.TryGetValue((classId, instanceId), out var injected))
        {
            return BuildCipError(service, injected.Status, injected.Additional);
        }

        if (TryHandleAdvancedCip(service, classId, instanceId, data, out byte[] advancedReply))
        {
            return advancedReply;
        }

        if (classId == CipProtocol.IdentityClassId && instanceId == 1 && service == (byte)CipServiceCode.GetAttributesAll)
        {
            return BuildCipSuccess(service, SerializeIdentityBody());
        }
        if (classId == CipProtocol.AssemblyClassId && attributeId == CipProtocol.AssemblyDataAttributeId)
        {
            if (service == (byte)CipServiceCode.GetAttributeSingle)
                return _assemblies.TryGetValue(instanceId, out byte[]? bytes) ? BuildCipSuccess(service, bytes) : BuildCipError(service, 0x05, []);
            if (service == (byte)CipServiceCode.SetAttributeSingle)
            {
                _assemblies[instanceId] = data.ToArray();
                return BuildCipSuccess(service, []);
            }
        }
        return BuildCipError(service, 0x05, []);
    }

    private static void ParseEpath(ReadOnlySpan<byte> epath, out ushort classId, out ushort instanceId, out ushort attributeId)
    {
        classId = instanceId = attributeId = 0;
        for (int idx = 0; idx + 2 <= epath.Length;)
        {
            byte seg = epath[idx];
            bool is16Bit = (seg & 0x01) != 0;
            ushort val = is16Bit ? BinaryPrimitives.ReadUInt16LittleEndian(epath.Slice(idx + 2, 2)) : epath[idx + 1];
            idx += is16Bit ? 4 : 2;
            switch (seg & 0xFE) { case 0x20: classId = val; break; case 0x24: instanceId = val; break; case 0x30: attributeId = val; break; }
        }
    }

    private byte[] BuildListIdentityResponse()
    {
        byte[] body = SerializeIdentityBody();
        byte[] result = new byte[2 + 4 + 2 + 16 + body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(0, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), (ushort)CipCpfItemType.ListIdentityResponse);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4, 2), (ushort)(2 + 16 + body.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6, 2), Identity.EncapsulationProtocolVersion);
        body.CopyTo(result.AsSpan(24));
        return result;
    }

    private byte[] SerializeIdentityBody()
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(Identity.ProductName);
        byte[] buf = new byte[15 + nameBytes.Length + 1];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), Identity.VendorId);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), Identity.DeviceType);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), Identity.ProductCode);
        buf[6] = Identity.RevisionMajor;
        buf[7] = Identity.RevisionMinor;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8, 2), Identity.Status);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(10, 4), Identity.SerialNumber);
        buf[14] = (byte)nameBytes.Length;
        nameBytes.CopyTo(buf.AsSpan(15));
        buf[15 + nameBytes.Length] = Identity.State;
        return buf;
    }

    private static byte[] BuildCipSuccess(byte reqService, ReadOnlySpan<byte> data)
    {
        byte[] reply = new byte[4 + data.Length];
        reply[0] = (byte)(reqService | 0x80);
        data.CopyTo(reply.AsSpan(4));
        return reply;
    }

    private static byte[] BuildCipError(byte reqService, byte status, ushort[] additional)
    {
        byte[] reply = new byte[4 + (additional.Length * 2)];
        reply[0] = (byte)(reqService | 0x80);
        reply[2] = status;
        reply[3] = (byte)additional.Length;
        for (int i = 0; i < additional.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(4 + (i * 2), 2), additional[i]);
        }
        return reply;
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int readTotal = 0;
        while (readTotal < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(readTotal), ct).ConfigureAwait(false);
            if (n == 0) return false;
            readTotal += n;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _acceptTask.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
