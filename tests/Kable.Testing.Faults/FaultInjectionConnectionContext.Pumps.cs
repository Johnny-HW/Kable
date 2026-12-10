namespace Kable.Testing.Faults;

using System;
using System.Buffers;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

public sealed partial class FaultInjectionConnectionContext
{
    private async Task ForwardPeerOutputAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                ReadResult result = await _peerOutboundPipe.Reader.ReadAsync(ct);
                ReadOnlySequence<byte> buffer = result.Buffer;
                if (!buffer.IsEmpty)
                {
                    _inboundWrites.Writer.TryWrite(buffer.ToArray());
                }

                _peerOutboundPipe.Reader.AdvanceTo(buffer.End);
                if (result.IsCompleted || result.IsCanceled)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task PumpInboundWritesAsync(CancellationToken ct)
    {
        FaultForwardDelegate pipeline = BuildPipeline(FaultDirection.Inbound, _sessionInboundPipe.Writer);
        try
        {
            while (await _inboundWrites.Reader.WaitToReadAsync(ct))
            {
                while (_inboundWrites.Reader.TryRead(out ReadOnlyMemory<byte> chunk))
                {
                    await pipeline(chunk, ct);
                }
            }

            await CompletePipelineAsync(FaultDirection.Inbound, _sessionInboundPipe.Writer, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (FaultTerminatedException)
        {
        }
        catch (Exception ex)
        {
            await _sessionInboundPipe.Writer.CompleteAsync(ex);
        }
    }

    private async Task PumpAsync(
        FaultDirection direction,
        PipeReader source,
        PipeWriter destination,
        CancellationToken ct)
    {
        FaultForwardDelegate pipeline = BuildPipeline(direction, destination);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                ReadResult result = await source.ReadAsync(ct);
                ReadOnlySequence<byte> buffer = result.Buffer;
                if (!buffer.IsEmpty)
                {
                    byte[] chunk = buffer.IsSingleSegment ? buffer.First.ToArray() : buffer.ToArray();
                    await pipeline(chunk, ct);
                }

                source.AdvanceTo(buffer.End);
                if (result.IsCompleted || result.IsCanceled)
                {
                    break;
                }
            }

            await CompletePipelineAsync(direction, destination, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (FaultTerminatedException)
        {
        }
    }

    private async Task CompletePipelineAsync(FaultDirection direction, PipeWriter destination, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return;
        }

        for (int i = 0; i < _faultPlans.Length; i++)
        {
            await _faultPlans[i].OnCompleteAsync(direction, destination, ct);
        }

        await destination.CompleteAsync();
    }

    private FaultForwardDelegate BuildPipeline(FaultDirection direction, PipeWriter destination)
    {
        FaultForwardDelegate current = (payload, token) => WriteToDestinationAsync(destination, payload, token);

        for (int i = _faultPlans.Length - 1; i >= 0; i--)
        {
            IFaultPlan plan = _faultPlans[i];
            FaultForwardDelegate next = current;
            current = (payload, token) => plan.OnBytesAsync(direction, payload, destination, next, token);
        }

        return current;
    }

    private static async ValueTask WriteToDestinationAsync(
        PipeWriter destination,
        ReadOnlyMemory<byte> payload,
        CancellationToken ct)
    {
        if (!payload.IsEmpty)
        {
            await destination.WriteAsync(payload, ct);
        }
    }
}
