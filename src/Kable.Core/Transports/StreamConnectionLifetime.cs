namespace Kable.Core.Transports;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Separates immediate transport abort from exactly-once asynchronous pipeline cleanup.</summary>
public sealed class StreamConnectionLifetime
{
    private static readonly OperationCanceledException s_abortedException = new("Transport connection aborted.");
    private readonly Stream _stream;
    private readonly Action _closeTransport;
    private readonly PipeReader _input;
    private readonly PipeWriter _output;
    private readonly CancellationTokenSource _closed = new();
    private readonly object _sync = new();
    private Task? _disposal;
    private int _aborted;

    public CancellationToken Closed { get; }

    public StreamConnectionLifetime(Stream stream, PipeReader input, PipeWriter output, Action closeTransport)
    {
        _stream = stream;
        _input = input;
        _output = output;
        _closeTransport = closeTransport;
        Closed = _closed.Token;
    }

    public void Abort()
    {
        lock (_sync)
        {
            if (_aborted != 0) return;
            _aborted = 1;
            try { _closed.Cancel(); }
            finally
            {
                try { _closeTransport(); }
                finally
                {
                    try { _input.CancelPendingRead(); }
                    catch (ObjectDisposedException ex) { System.Diagnostics.Debug.WriteLine($"[StreamConnectionLifetime] CancelPendingRead ignored after completion: {ex.Message}"); }
                    finally
                    {
                        try { _output.CancelPendingFlush(); }
                        catch (ObjectDisposedException ex) { System.Diagnostics.Debug.WriteLine($"[StreamConnectionLifetime] CancelPendingFlush ignored after completion: {ex.Message}"); }
                    }
                }
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync) return new ValueTask(_disposal ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        var errors = new List<Exception>();
        try { Abort(); } catch (Exception error) { errors.Add(error); }
        try { await _input.CompleteAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        try { await _output.CompleteAsync(s_abortedException).ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        try
        {
#if NETSTANDARD2_0
            _stream.Dispose();
#else
            await _stream.DisposeAsync().ConfigureAwait(false);
#endif
        }
        catch (Exception error) { errors.Add(error); }
        finally { _closed.Dispose(); }
        if (errors.Count > 0) throw new AggregateException("Connection cleanup failed after releasing all resources.", errors);
    }
}
