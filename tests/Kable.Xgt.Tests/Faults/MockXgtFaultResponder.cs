namespace Kable.Xgt.Tests.Faults;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Testing.Faults;
using Kable.Xgt.Codecs;
using Kable.Xgt.Protocol;

internal sealed class MockXgtFaultResponder : IAsyncDisposable
{
    private readonly FaultInjectionConnectionContext _ctx;
    private readonly XgtCodec _codec = new();
    private readonly MockXgtMemoryStore _store = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pumpTask;

    public List<XgtFrame> ReceivedFrames { get; }
        = [];

    public MockXgtFaultResponder(FaultInjectionConnectionContext ctx)
    {
        _ctx = ctx;
        _pumpTask = Task.Run(() => RunAsync(_cts.Token));
    }

    public void InjectError(string variable, ushort errorStatus, ushort errorCode)
        => _store.InjectError(variable, errorStatus, errorCode);

    public void SetVariableDelay(string variable, TimeSpan delay)
        => _store.SetVariableDelay(variable, delay);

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
                while (_codec.TryDecode(ref seq, out var frame))
                {
                    lock (ReceivedFrames) ReceivedFrames.Add(frame);
                    inFlight.Add(HandleFrameAsync(frame, ct));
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

    private async Task HandleFrameAsync(XgtFrame req, CancellationToken ct)
    {
        (byte[] replyPayload, TimeSpan delay) = _store.Dispatch(req.Payload.Span);
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, ct);
        }

        var rspHeader = new XgtHeader(
            PlcInfo: req.Header.PlcInfo,
            CpuInfo: req.Header.CpuInfo,
            Source: XgtSourceOfFrame.PlcToClient,
            InvokeId: req.Header.InvokeId,
            Length: (ushort)replyPayload.Length,
            FEnetPosition: req.Header.FEnetPosition,
            Bcc: 0);

        var writer = new ArrayBufferWriter<byte>();
        _codec.Encode(new XgtFrame(rspHeader, replyPayload), writer);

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
