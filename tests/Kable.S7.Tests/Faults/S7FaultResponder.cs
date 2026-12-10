namespace Kable.S7.Tests.Faults;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.S7.Codecs;
using Kable.S7.Protocol;
using Kable.Testing.Faults;

internal sealed class S7FaultResponder : IAsyncDisposable
{
    private readonly FaultInjectionConnectionContext _context;
    private readonly S7Codec _codec = new();
    private readonly ConcurrentDictionary<ushort, byte[]> _dataBlocks = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pumpTask;

    public ushort ServerMaxPduSize { get; set; } = S7ProtocolConstants.DefaultPduSize;
    public ushort ServerMaxAmqCalling { get; set; } = 8;

    public S7FaultResponder(FaultInjectionConnectionContext context)
    {
        _context = context;
        _pumpTask = Task.Run(() => RunAsync(_cts.Token));
    }

    public byte[] GetDbMemory(ushort dbNumber) => _dataBlocks.GetOrAdd(dbNumber, _ => new byte[4096]);

    private async Task RunAsync(CancellationToken ct)
    {
        var writer = new ArrayBufferWriter<byte>();
        PipeReader reader = _context.PeerInput;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                ReadResult result = await reader.ReadAsync(ct);
                ReadOnlySequence<byte> buffer = result.Buffer;

                while (_codec.TryDecode(ref buffer, out S7Frame request))
                {
                    S7Frame reply = HandleRequest(request);
                    writer.Clear();
                    _codec.Encode(reply, writer);
                    await _context.WriteInboundAsync(writer.WrittenMemory.ToArray(), ct);
                }

                reader.AdvanceTo(buffer.Start, buffer.End);
                if (result.IsCompleted || result.IsCanceled)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private S7Frame HandleRequest(S7Frame frame)
    {
        if (frame.CotpPduType == S7ProtocolConstants.CotpConnectionRequest)
        {
            return S7PduBuilder.BuildCotpConnectionConfirm(1, 2, 0x0100, 0x0102);
        }

        ReadOnlySpan<byte> pdu = frame.S7Pdu.Span;
        ushort pduRef = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(4, 2));
        ushort paramLen = BinaryPrimitives.ReadUInt16BigEndian(pdu.Slice(6, 2));
        ReadOnlySpan<byte> param = pdu.Slice(S7ProtocolConstants.S7JobHeaderSize, paramLen);
        ReadOnlySpan<byte> data = pdu.Slice(S7ProtocolConstants.S7JobHeaderSize + paramLen);

        return (S7Function)param[0] switch
        {
            S7Function.SetupComm => HandleSetupComm(pduRef, param),
            S7Function.ReadVar => HandleReadVar(pduRef, param),
            S7Function.WriteVar => HandleWriteVar(pduRef, param, data),
            _ => BuildAckData(pduRef, param[0], [param[0], 0], [])
        };
    }

    private S7Frame HandleSetupComm(ushort pduRef, ReadOnlySpan<byte> param)
    {
        ushort calling = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(param.Slice(2, 2)), ServerMaxAmqCalling);
        ushort called = BinaryPrimitives.ReadUInt16BigEndian(param.Slice(4, 2));
        ushort pdu = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(param.Slice(6, 2)), ServerMaxPduSize);
        byte[] resp = new byte[8];
        resp[0] = (byte)S7Function.SetupComm;
        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(2, 2), calling);
        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(4, 2), called);
        BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(6, 2), pdu);
        return BuildAckData(pduRef, (byte)S7Function.SetupComm, resp, []);
    }

    private S7Frame HandleReadVar(ushort pduRef, ReadOnlySpan<byte> param)
    {
        byte count = param[1];
        var writer = new ArrayBufferWriter<byte>();
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> spec = param.Slice(2 + (i * S7ProtocolConstants.S7VarSpecItemSize), S7ProtocolConstants.S7VarSpecItemSize);
            ushort itemLen = BinaryPrimitives.ReadUInt16BigEndian(spec.Slice(4, 2));
            ushort db = BinaryPrimitives.ReadUInt16BigEndian(spec.Slice(6, 2));
            int bitAddr = (spec[9] << 16) | (spec[10] << 8) | spec[11];
            int byteOffset = bitAddr / 8;
            byte[] mem = GetDbMemory(db);
            bool isBit = spec[3] == (byte)S7TransportSize.Bit;

            if (isBit)
            {
                bool bit = (mem[byteOffset] & (1 << (bitAddr % 8))) != 0;
                int size = i < count - 1 ? 6 : 5;
                Span<byte> dst = writer.GetSpan(size);
                dst[0] = (byte)S7ReturnCode.Success;
                dst[1] = (byte)S7DataTransportSize.Bit;
                dst[2] = 0x00;
                dst[3] = 0x01;
                dst[4] = bit ? (byte)0x01 : (byte)0x00;
                if (i < count - 1) dst[5] = 0x00;
                writer.Advance(size);
                continue;
            }

            bool fill = (itemLen & 1) != 0 && i < count - 1;
            int total = 4 + itemLen + (fill ? 1 : 0);
            Span<byte> buf = writer.GetSpan(total);
            buf[0] = (byte)S7ReturnCode.Success;
            buf[1] = (byte)S7DataTransportSize.ByteWordDWord;
            BinaryPrimitives.WriteUInt16BigEndian(buf.Slice(2, 2), (ushort)(itemLen * 8));
            mem.AsSpan(byteOffset, itemLen).CopyTo(buf.Slice(4));
            if (fill) buf[4 + itemLen] = 0x00;
            writer.Advance(total);
        }

        return BuildAckData(pduRef, (byte)S7Function.ReadVar, [(byte)S7Function.ReadVar, count], writer.WrittenSpan);
    }

    private S7Frame HandleWriteVar(ushort pduRef, ReadOnlySpan<byte> param, ReadOnlySpan<byte> data)
    {
        byte count = param[1];
        byte[] ack = new byte[count];
        int offset = 0;

        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> spec = param.Slice(2 + (i * S7ProtocolConstants.S7VarSpecItemSize), S7ProtocolConstants.S7VarSpecItemSize);
            ushort itemLen = BinaryPrimitives.ReadUInt16BigEndian(spec.Slice(4, 2));
            ushort db = BinaryPrimitives.ReadUInt16BigEndian(spec.Slice(6, 2));
            int bitAddr = (spec[9] << 16) | (spec[10] << 8) | spec[11];
            int byteOffset = bitAddr / 8;
            byte[] mem = GetDbMemory(db);
            bool isBit = spec[3] == (byte)S7TransportSize.Bit;

            var dataSizeType = (S7DataTransportSize)data[offset + 1];
            ushort rawLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 2, 2));
            int payloadBytes = dataSizeType is S7DataTransportSize.ByteWordDWord or S7DataTransportSize.Integer
                ? (rawLen + 7) / 8
                : rawLen;
            ReadOnlySpan<byte> payload = data.Slice(offset + 4, payloadBytes);
            offset += 4 + payloadBytes;
            if ((payloadBytes & 1) != 0 && i < count - 1) offset += 1;

            if (isBit)
            {
                byte mask = (byte)(1 << (bitAddr % 8));
                if (payload[0] != 0) mem[byteOffset] |= mask;
                else mem[byteOffset] &= (byte)~mask;
            }
            else
            {
                payload.Slice(0, itemLen).CopyTo(mem.AsSpan(byteOffset));
            }

            ack[i] = (byte)S7ReturnCode.Success;
        }

        return BuildAckData(pduRef, (byte)S7Function.WriteVar, [(byte)S7Function.WriteVar, count], ack);
    }

    private static S7Frame BuildAckData(ushort pduRef, byte fn, ReadOnlySpan<byte> param, ReadOnlySpan<byte> data)
    {
        byte[] pdu = new byte[S7ProtocolConstants.S7AckDataHeaderSize + param.Length + data.Length];
        pdu[0] = S7ProtocolConstants.S7Magic;
        pdu[1] = (byte)S7Rosctr.AckData;
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(4, 2), pduRef);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(6, 2), (ushort)param.Length);
        BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(8, 2), (ushort)data.Length);
        param.CopyTo(pdu.AsSpan(S7ProtocolConstants.S7AckDataHeaderSize));
        data.CopyTo(pdu.AsSpan(S7ProtocolConstants.S7AckDataHeaderSize + param.Length));
        return S7Frame.CreateCotpData(pdu);
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try { await _pumpTask; }
        catch (OperationCanceledException) { }
        _cts.Dispose();
    }
}
