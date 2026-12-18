namespace Kable.Hsms;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;

/// <summary>
/// Wraps an <see cref="IConnectionListener"/> to enforce HSMS idle T8 intercharacter timeout on partial frames.
/// </summary>
internal sealed class HsmsT8ConnectionListener : IConnectionListener
{
    private readonly IConnectionListener _inner;
    private readonly HsmsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string> _onT8Timeout;

    public HsmsT8ConnectionListener(
        IConnectionListener inner,
        HsmsOptions options,
        TimeProvider timeProvider,
        Action<string> onT8Timeout)
    {
        _inner = inner;
        _options = options;
        _timeProvider = timeProvider;
        _onT8Timeout = onT8Timeout;
    }

    public async ValueTask<IConnectionContext> AcceptAsync(CancellationToken ct = default)
    {
        IConnectionContext inner = await _inner.AcceptAsync(ct).ConfigureAwait(false);
        return new HsmsT8ConnectionContext(inner, _options, _timeProvider, _onT8Timeout);
    }

    public void Stop() => _inner.Stop();

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Takes ownership of wrapped listener.")]
    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

internal sealed class HsmsT8ConnectionContext : IConnectionContext
{
    private readonly IConnectionContext _inner;
    private readonly HsmsT8PipeReader _input;

    public HsmsT8ConnectionContext(
        IConnectionContext inner,
        HsmsOptions options,
        TimeProvider timeProvider,
        Action<string> onT8Timeout)
    {
        _inner = inner;
        _input = new HsmsT8PipeReader(inner.Input, options, timeProvider, onT8Timeout);
    }

    public string ConnectionId => _inner.ConnectionId;
    public string EndpointDescription => _inner.EndpointDescription;
    public PipeReader Input => _input;
    public PipeWriter Output => _inner.Output;
    public CancellationToken ConnectionClosed => _inner.ConnectionClosed;

    public void Abort(string reason) => _inner.Abort(reason);

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Takes ownership of wrapped IConnectionContext.")]
    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

internal sealed class HsmsT8PipeReader : PipeReader
{
    private readonly PipeReader _inner;
    private readonly HsmsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string> _onT8Timeout;
    private bool _hasPartialFrame;

    public HsmsT8PipeReader(
        PipeReader inner,
        HsmsOptions options,
        TimeProvider timeProvider,
        Action<string> onT8Timeout)
    {
        _inner = inner;
        _options = options;
        _timeProvider = timeProvider;
        _onT8Timeout = onT8Timeout;
    }

    public override void AdvanceTo(SequencePosition consumed)
    {
        _hasPartialFrame = false;
        _inner.AdvanceTo(consumed);
    }

    public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
    {
        _hasPartialFrame = !consumed.Equals(examined);
        _inner.AdvanceTo(consumed, examined);
    }

    public override void CancelPendingRead() => _inner.CancelPendingRead();

    public override void Complete(Exception? exception = null) => _inner.Complete(exception);

    public override ValueTask CompleteAsync(Exception? exception = null) => _inner.CompleteAsync(exception);

    public override bool TryRead(out ReadResult result) => _inner.TryRead(out result);

    public override async ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        TimeSpan t8 = _options.T8NetworkIntercharacterTimeout;
        if (!_hasPartialFrame || t8 <= TimeSpan.Zero)
        {
            return await _inner.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

        using var t8Cts = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, t8Cts.Token);
        ITimer timer = _timeProvider.CreateTimer(
            static state => CancelSafe((CancellationTokenSource)state!),
            t8Cts,
            t8,
            Timeout.InfiniteTimeSpan);

        try
        {
            ReadResult result = await _inner.ReadAsync(linked.Token).ConfigureAwait(false);
            if (result.IsCanceled && t8Cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw CreateT8TimeoutException(t8, inner: null);
            }

            return result;
        }
        catch (OperationCanceledException ex) when (t8Cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw CreateT8TimeoutException(t8, ex);
        }
        finally
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }
    }

    private ProtocolViolationException CreateT8TimeoutException(TimeSpan t8, Exception? inner)
    {
        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"HSMS T8 network intercharacter timeout ({t8.TotalMilliseconds:F0} ms) exceeded.");
        _onT8Timeout(message);
        return inner is null
            ? new ProtocolViolationException(message)
            : new ProtocolViolationException(message, inner);
    }

    private static void CancelSafe(CancellationTokenSource cts)
    {
        try
        {
            _ = cts.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // Read completed and disposed CTS concurrently.
        }
    }
}
