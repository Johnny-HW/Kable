namespace Kable.Melsec.Tests.Faults;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Melsec;
using Kable.Melsec.Codecs;
using Kable.Melsec.Protocol;
using Kable.Testing.Faults;

internal sealed class MockSlmpResponder : IAsyncDisposable
{
    private readonly FaultInjectionConnectionContext _ctx;
    private readonly MelsecSlmpCodec _codec;
    private readonly ConcurrentDictionary<(byte Device, int Address), ushort> _words = new();
    private readonly ConcurrentDictionary<(byte Device, int Address), bool> _bits = new();
    private readonly ConcurrentDictionary<(MelsecDeviceCode Device, int Address), TimeSpan> _delays = new();
    private readonly ConcurrentDictionary<(MelsecDeviceCode Device, int Address), ushort> _errors = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pumpTask;

    public List<Slmp3EFrame> ReceivedRequests { get; }
        = [];

    public MockSlmpResponder(FaultInjectionConnectionContext ctx, MelsecFrameType frameType = MelsecFrameType.Frame3E)
    {
        _ctx = ctx;
        _codec = new MelsecSlmpCodec(maxFrameSize: 65536, frameType: frameType);
        _pumpTask = Task.Run(() => RunAsync(_cts.Token));
    }

    public void SetDelay(MelsecDeviceCode device, int address, TimeSpan delay)
        => _delays[(device, address)] = delay;

    public void InjectError(MelsecDeviceCode device, int address, ushort endCode)
        => _errors[(device, address)] = endCode;

    private async Task RunAsync(CancellationToken ct)
    {
        var inFlight = new List<Task>();
        var seqBuffer = new ArrayBufferWriter<byte>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var readResult = await _ctx.PeerInput.ReadAsync(ct);
                if (readResult.IsCanceled) break;
                var buffer = readResult.Buffer;
                if (buffer.IsEmpty && readResult.IsCompleted) break;

                foreach (var segment in buffer) seqBuffer.Write(segment.Span);
                _ctx.PeerInput.AdvanceTo(buffer.End);

                var seq = new ReadOnlySequence<byte>(seqBuffer.WrittenMemory);
                while (_codec.TryDecode(ref seq, out var req))
                {
                    lock (ReceivedRequests) ReceivedRequests.Add(req);
                    inFlight.Add(HandleRequestAsync(req, ct));
                }

                byte[] remaining = seq.ToArray();
                seqBuffer.Clear();
                if (remaining.Length > 0) seqBuffer.Write(remaining);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Expected during responder shutdown.
        }
        finally
        {
            try
            {
                await Task.WhenAll(inFlight);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                // Expected during responder shutdown.
            }
        }
    }

    private async Task HandleRequestAsync(Slmp3EFrame req, CancellationToken ct)
    {
        (MelsecDeviceCode device, int headNo, ushort points, bool isBit, int payloadOffset) = ParseHeader(req);

        if (_delays.TryGetValue((device, headNo), out var delay) && delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, ct);
        }

        Slmp3EFrame rsp = ExecuteRequest(req, device, headNo, points, isBit, payloadOffset);
        var writer = new ArrayBufferWriter<byte>();
        _codec.Encode(rsp, writer);

        await _writeGate.WaitAsync(ct);
        try
        {
            await _ctx.WriteInboundAsync(writer.WrittenMemory, ct);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static (MelsecDeviceCode Device, int HeadNo, ushort Points, bool IsBit, int PayloadOffset) ParseHeader(Slmp3EFrame req)
    {
        bool isIqR = req.Subcommand is 0x0002 or 0x0003;
        bool isBit = req.Subcommand is 0x0001 or 0x0003;
        ReadOnlySpan<byte> span = req.Data.Span;
        if (isIqR)
        {
            int headNo = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(0, 4));
            var device = (MelsecDeviceCode)BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(4, 2));
            ushort points = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(6, 2));
            return (device, headNo, points, isBit, 8);
        }

        int qnaHead = span[0] | (span[1] << 8) | (span[2] << 16);
        var qnaDev = (MelsecDeviceCode)span[3];
        ushort qnaPts = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(4, 2));
        return (qnaDev, qnaHead, qnaPts, isBit, 6);
    }

    private Slmp3EFrame ExecuteRequest(
        Slmp3EFrame req, MelsecDeviceCode device, int headNo, ushort points, bool isBit, int payloadOffset)
    {
        var frameType = req.Is4E ? MelsecFrameType.Frame4E : MelsecFrameType.Frame3E;
        if (_errors.TryGetValue((device, headNo), out ushort endCode))
        {
            return Slmp3EFrame.CreateResponse(
                endCode, ReadOnlyMemory<byte>.Empty, req.NetworkNo, req.PcNo, req.DestModuleIo, req.DestModuleStation, frameType, req.SerialNo);
        }

        if (req.Command == 0x0401)
        {
            byte[] data = isBit ? ReadBits(device, headNo, points) : ReadWords(device, headNo, points);
            return Slmp3EFrame.CreateResponse(
                0, data, req.NetworkNo, req.PcNo, req.DestModuleIo, req.DestModuleStation, frameType, req.SerialNo);
        }

        ReadOnlySpan<byte> writeData = req.Data.Span.Slice(payloadOffset);
        if (isBit) WriteBits(device, headNo, points, writeData);
        else WriteWords(device, headNo, points, writeData);
        return Slmp3EFrame.CreateResponse(
            0, ReadOnlyMemory<byte>.Empty, req.NetworkNo, req.PcNo, req.DestModuleIo, req.DestModuleStation, frameType, req.SerialNo);
    }

    private byte[] ReadWords(MelsecDeviceCode device, int headNo, ushort points)
    {
        byte[] data = new byte[points * 2];
        for (int i = 0; i < points; i++)
        {
            ushort val = _words.TryGetValue(((byte)device, headNo + i), out ushort v) ? v : (ushort)0;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2, 2), val);
        }
        return data;
    }

    private void WriteWords(MelsecDeviceCode device, int headNo, ushort points, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < points; i++)
        {
            _words[((byte)device, headNo + i)] = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(i * 2, 2));
        }
    }

    private byte[] ReadBits(MelsecDeviceCode device, int headNo, ushort points)
    {
        byte[] data = new byte[(points + 1) / 2];
        for (int i = 0; i < points; i++)
        {
            bool on = _bits.TryGetValue(((byte)device, headNo + i), out bool b) && b;
            if (on) data[i / 2] |= (i % 2 == 0) ? (byte)0x10 : (byte)0x01;
        }
        return data;
    }

    private void WriteBits(MelsecDeviceCode device, int headNo, ushort points, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < points; i++)
        {
            bool on = (i % 2 == 0) ? (data[i / 2] & 0x10) != 0 : (data[i / 2] & 0x01) != 0;
            _bits[((byte)device, headNo + i)] = on;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try
        {
            await _pumpTask;
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            // Expected during responder shutdown.
        }
        _writeGate.Dispose();
        _cts.Dispose();
    }
}
