namespace Kable.Testing.Faults;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;

public sealed class FaultInjectionConnectionContext : IConnectionContext
{
    private readonly Pipe _sessionInboundPipe;
    private readonly Pipe _sessionOutboundPipe;
    private readonly Pipe _peerInboundPipe;
    private readonly Pipe _peerOutboundPipe;
    private readonly IReadOnlyList<IFaultPlan> _faultPlans;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _inboundWriteGate = new(1, 1);
    private readonly object _lifetime = new();
    private readonly Task _inboundPumpTask;
    private readonly Task _outboundPumpTask;
    private Task? _disposeTask;
    private int _isDisposed;
    private bool _aborted;

    public string ConnectionId { get; }
    public string EndpointDescription { get; }
    public string? AbortReason { get; private set; }
    public PipeReader Input => _sessionInboundPipe.Reader;
    public PipeWriter Output => _sessionOutboundPipe.Writer;
    public PipeReader PeerInput => _peerInboundPipe.Reader;
    public PipeWriter PeerOutput => _peerOutboundPipe.Writer;
    public CancellationToken ConnectionClosed { get; }

    public FaultInjectionConnectionContext(params IFaultPlan[] faultPlans)
        : this((IReadOnlyList<IFaultPlan>)faultPlans)
    {
    }

    public FaultInjectionConnectionContext(
        IReadOnlyList<IFaultPlan> faultPlans,
        string? connectionId = null,
        string endpointDescription = "Fault-Injection Simulator",
        PipeOptions? pipeOptions = null)
    {
        ArgumentNullException.ThrowIfNull(faultPlans);
        _faultPlans = [.. faultPlans];
        ConnectionId = connectionId ?? Guid.NewGuid().ToString("N");
        EndpointDescription = endpointDescription;
        ConnectionClosed = _cts.Token;

        var options = pipeOptions ?? new PipeOptions(
            pauseWriterThreshold: 1024 * 1024,
            resumeWriterThreshold: 512 * 1024);

        _sessionInboundPipe = new Pipe(options);
        _sessionOutboundPipe = new Pipe(options);
        _peerInboundPipe = new Pipe(options);
        _peerOutboundPipe = new Pipe(options);

        _inboundPumpTask = PumpAsync(
            FaultDirection.Inbound,
            _peerOutboundPipe.Reader,
            _sessionInboundPipe.Writer,
            _cts.Token);

        _outboundPumpTask = PumpAsync(
            FaultDirection.Outbound,
            _sessionOutboundPipe.Reader,
            _peerInboundPipe.Writer,
            _cts.Token);
    }

    public async ValueTask WriteInboundAsync(ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _isDisposed) != 0)
        {
            throw new ObjectDisposedException(nameof(FaultInjectionConnectionContext));
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, ConnectionClosed);
        await _inboundWriteGate.WaitAsync(linked.Token);
        try
        {
            if (Volatile.Read(ref _isDisposed) != 0)
            {
                throw new ObjectDisposedException(nameof(FaultInjectionConnectionContext));
            }

            await _peerOutboundPipe.Writer.WriteAsync(payload, linked.Token);
        }
        finally
        {
            _inboundWriteGate.Release();
        }
    }

    public ValueTask CompleteInboundAsync(Exception? exception = null) =>
        _peerOutboundPipe.Writer.CompleteAsync(exception);

    public void Abort(string reason)
    {
        lock (_lifetime)
        {
            if (_aborted || _isDisposed != 0)
            {
                return;
            }

            _aborted = true;
            AbortReason = reason;
            try
            {
                _cts.Cancel();
            }
            finally
            {
                _sessionInboundPipe.Reader.CancelPendingRead();
                _sessionOutboundPipe.Writer.CancelPendingFlush();
                _peerInboundPipe.Reader.CancelPendingRead();
                _peerOutboundPipe.Writer.CancelPendingFlush();
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifetime)
        {
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        lock (_lifetime)
        {
            _isDisposed = 1;
        }

        await _cts.CancelAsync();
        _sessionInboundPipe.Reader.CancelPendingRead();
        _sessionOutboundPipe.Writer.CancelPendingFlush();
        _peerInboundPipe.Reader.CancelPendingRead();
        _peerOutboundPipe.Writer.CancelPendingFlush();

        await AwaitPumpSafeAsync(_inboundPumpTask);
        await AwaitPumpSafeAsync(_outboundPumpTask);

        await _inboundWriteGate.WaitAsync();
        _inboundWriteGate.Release();

        await _sessionInboundPipe.Reader.CompleteAsync();
        await _sessionOutboundPipe.Writer.CompleteAsync();
        await _peerInboundPipe.Reader.CompleteAsync();
        await _peerOutboundPipe.Writer.CompleteAsync();
        await _sessionInboundPipe.Writer.CompleteAsync();
        await _sessionOutboundPipe.Reader.CompleteAsync();
        await _peerInboundPipe.Writer.CompleteAsync();
        await _peerOutboundPipe.Reader.CompleteAsync();

        _inboundWriteGate.Dispose();
        _cts.Dispose();
    }

    private static async Task AwaitPumpSafeAsync(Task pumpTask)
    {
        try
        {
            await pumpTask;
        }
        catch (OperationCanceledException)
        {
            // Expected during Abort or DisposeAsync.
        }
        catch (ObjectDisposedException)
        {
            // Expected if pipe was already completed during teardown.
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
                    if (buffer.IsSingleSegment)
                    {
                        await pipeline(buffer.First, ct);
                    }
                    else
                    {
                        byte[] combined = buffer.ToArray();
                        await pipeline(combined, ct);
                    }
                }

                source.AdvanceTo(buffer.End);
                if (result.IsCompleted || result.IsCanceled)
                {
                    break;
                }
            }

            if (!ct.IsCancellationRequested)
            {
                for (int i = 0; i < _faultPlans.Count; i++)
                {
                    await _faultPlans[i].OnCompleteAsync(direction, destination, ct);
                }

                await destination.CompleteAsync();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (FaultTerminatedException)
        {
            // Fault plan explicitly completed destination (e.g., simulated TCP RST).
        }
    }

    private FaultForwardDelegate BuildPipeline(FaultDirection direction, PipeWriter destination)
    {
        FaultForwardDelegate current = (payload, token) => WriteToDestinationAsync(destination, payload, token);

        for (int i = _faultPlans.Count - 1; i >= 0; i--)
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
        if (payload.IsEmpty)
        {
            return;
        }

        await destination.WriteAsync(payload, ct);
    }
}
