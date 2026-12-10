namespace Kable.Testing.Faults;

using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kable.Core;

public sealed partial class FaultInjectionConnectionContext : IConnectionContext
{
    private readonly Pipe _sessionInboundPipe;
    private readonly Pipe _sessionOutboundPipe;
    private readonly Pipe _peerInboundPipe;
    private readonly Pipe _peerOutboundPipe;
    private readonly Channel<ReadOnlyMemory<byte>> _inboundWrites;
    private readonly IFaultPlan[] _faultPlans;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lifetime = new();
    private readonly Task _inboundPumpTask;
    private readonly Task _outboundPumpTask;
    private readonly Task _peerOutputForwardTask;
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
        : this((System.Collections.Generic.IReadOnlyList<IFaultPlan>)faultPlans)
    {
    }

    public FaultInjectionConnectionContext(
        System.Collections.Generic.IReadOnlyList<IFaultPlan> faultPlans,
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
        _inboundWrites = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(
            new UnboundedChannelOptions { SingleReader = true });

        _inboundPumpTask = PumpInboundWritesAsync(_cts.Token);
        _peerOutputForwardTask = ForwardPeerOutputAsync(_cts.Token);
        _outboundPumpTask = PumpAsync(
            FaultDirection.Outbound,
            _sessionOutboundPipe.Reader,
            _peerInboundPipe.Writer,
            _cts.Token);
    }

    public ValueTask WriteInboundAsync(ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(ct);
        }

        byte[] copy = payload.IsEmpty ? Array.Empty<byte>() : payload.ToArray();
        lock (_lifetime)
        {
            if (_isDisposed != 0)
            {
                return ValueTask.FromException(new ObjectDisposedException(nameof(FaultInjectionConnectionContext)));
            }

            if (_aborted || _cts.IsCancellationRequested)
            {
                return ValueTask.FromException(new OperationCanceledException(ConnectionClosed));
            }

            // Preserve discrete write boundaries instead of letting System.IO.Pipelines merge rapid writes.
            _inboundWrites.Writer.TryWrite(copy);
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask CompleteInboundAsync(Exception? exception = null)
    {
        try
        {
            await _peerOutboundPipe.Writer.CompleteAsync(exception);
        }
        catch (InvalidOperationException)
        {
        }

        _inboundWrites.Writer.TryComplete(exception);
    }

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
            _inboundWrites.Writer.TryComplete();
            try
            {
                _cts.Cancel();
            }
            finally
            {
                CancelPendingPipeOperations();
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
            _inboundWrites.Writer.TryComplete();
        }

        await _cts.CancelAsync();
        CancelPendingPipeOperations();

        await AwaitPumpSafeAsync(_peerOutputForwardTask);
        await AwaitPumpSafeAsync(_inboundPumpTask);
        await AwaitPumpSafeAsync(_outboundPumpTask);

        await _sessionInboundPipe.Reader.CompleteAsync();
        await _sessionOutboundPipe.Writer.CompleteAsync();
        await _peerInboundPipe.Reader.CompleteAsync();
        await _peerOutboundPipe.Writer.CompleteAsync();
        await _sessionInboundPipe.Writer.CompleteAsync();
        await _sessionOutboundPipe.Reader.CompleteAsync();
        await _peerInboundPipe.Writer.CompleteAsync();
        await _peerOutboundPipe.Reader.CompleteAsync();

        _cts.Dispose();
    }

    private void CancelPendingPipeOperations()
    {
        _sessionInboundPipe.Reader.CancelPendingRead();
        _sessionOutboundPipe.Writer.CancelPendingFlush();
        _peerInboundPipe.Reader.CancelPendingRead();
        _peerOutboundPipe.Writer.CancelPendingFlush();
    }

    private static async Task AwaitPumpSafeAsync(Task pumpTask)
    {
        try
        {
            await pumpTask;
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
