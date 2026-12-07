namespace Kable.Engine.Outbound;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;

internal interface IOutboundCancellationSource
{
    bool IsCanceled { get; }
}

internal interface IOutboundFailureSink
{
    void MarkSent();
    bool TryFail(Exception reason);
}

/// <summary>
/// Pooled, zero-allocation outbound command completion primitive with atomic 2-owner lifetime tracking.
/// Owner 1: producer/awaiter (releases on <see cref="IValueTaskSource{TResult}.GetResult"/>).
/// Owner 2: outbound pump or drain path (releases after <see cref="TrySetResult"/>/<see cref="TrySetException"/>/<see cref="TrySetCanceled"/>).
/// </summary>
internal sealed class OutboundCommand<TMessage> : IValueTaskSource<bool>
{
    private const int MaxPoolSize = 64;

    private static readonly ConcurrentStack<OutboundCommand<TMessage>> s_pool = new();
    private static int s_poolCount;

    private readonly bool _isPooled;
    private ManualResetValueTaskSourceCore<bool> _core;
    private Task? _completionTask;
    private IOutboundCancellationSource? _cancelSource;
    private IOutboundFailureSink? _failureSink;
    private int _refCount;
    private int _completed;
    private bool _fireAndForget;

    private OutboundCommand(
        TMessage message,
        bool isUrgent,
        CancellationToken cancellationToken,
        Func<bool>? externalCancelCheck,
        IOutboundCancellationSource? cancelSource,
        bool isPooled,
        bool fireAndForget = false,
        IOutboundFailureSink? failureSink = null)
    {
        _isPooled = isPooled;
        _core.RunContinuationsAsynchronously = true;
        Initialize(message, isUrgent, cancellationToken, externalCancelCheck, cancelSource, fireAndForget, failureSink);
    }

    public TMessage Message { get; private set; } = default!;

    public bool IsUrgent { get; private set; }

    public CancellationToken CancellationToken { get; private set; }

    public Func<bool>? ExternalCancelCheck { get; private set; }

    public bool IsCanceled =>
        CancellationToken.IsCancellationRequested ||
        (_cancelSource?.IsCanceled ?? false) ||
        (ExternalCancelCheck?.Invoke() ?? false);

    public ValueTask<bool> CompletionValueTask => new(this, _core.Version);

    public Task CompletionTask => _completionTask ??= new ValueTask<bool>(this, _core.Version).AsTask();

    internal static int PoolCount => s_pool.Count;

    public static OutboundCommand<TMessage> Rent(
        TMessage message,
        bool isUrgent,
        CancellationToken cancellationToken = default,
        Func<bool>? externalCancelCheck = null,
        IOutboundCancellationSource? cancelSource = null)
    {
        if (s_pool.TryPop(out var cmd))
        {
            Interlocked.Decrement(ref s_poolCount);
            cmd.Initialize(message, isUrgent, cancellationToken, externalCancelCheck, cancelSource);
            return cmd;
        }

        return new OutboundCommand<TMessage>(
            message, isUrgent, cancellationToken, externalCancelCheck, cancelSource, isPooled: true);
    }

    public static OutboundCommand<TMessage> RentFireAndForget(
        TMessage message,
        bool isUrgent,
        CancellationToken cancellationToken = default,
        IOutboundCancellationSource? cancelSource = null,
        IOutboundFailureSink? failureSink = null)
    {
        if (s_pool.TryPop(out var cmd))
        {
            Interlocked.Decrement(ref s_poolCount);
            cmd.Initialize(message, isUrgent, cancellationToken, null, cancelSource, fireAndForget: true, failureSink);
            return cmd;
        }

        return new OutboundCommand<TMessage>(
            message, isUrgent, cancellationToken, null, cancelSource, isPooled: true, fireAndForget: true, failureSink);
    }

    public static OutboundCommand<TMessage> CreateUnpooled(
        TMessage message,
        bool isUrgent,
        CancellationToken cancellationToken = default,
        Func<bool>? externalCancelCheck = null,
        IOutboundCancellationSource? cancelSource = null)
    {
        return new OutboundCommand<TMessage>(
            message, isUrgent, cancellationToken, externalCancelCheck, cancelSource, isPooled: false);
    }

    public void NotifySent() => _failureSink?.MarkSent();

    public bool TrySetResult(bool result)
    {
        if (Interlocked.CompareExchange(ref _completed, 1, 0) != 0)
        {
            return false;
        }

        if (!_fireAndForget)
        {
            _core.SetResult(result);
        }

        ReleaseOwner();
        return true;
    }

    public bool TrySetException(Exception ex)
    {
        if (ex is null)
        {
            throw new ArgumentNullException(nameof(ex));
        }

        if (Interlocked.CompareExchange(ref _completed, 1, 0) != 0)
        {
            return false;
        }

        if (_fireAndForget)
        {
            _failureSink?.TryFail(ex);
        }
        else
        {
            _core.SetException(ex);
        }

        ReleaseOwner();
        return true;
    }

    public bool TrySetCanceled(CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _completed, 1, 0) != 0)
        {
            return false;
        }

        if (_fireAndForget)
        {
            _failureSink?.TryFail(new OperationCanceledException(ct));
        }
        else
        {
            _core.SetException(new OperationCanceledException(ct));
        }

        ReleaseOwner();
        return true;
    }

    /// <summary>
    /// Releases owner counts when a pooled command failed to enter the outbound queue
    /// and will never be awaited or processed by the pump.
    /// </summary>
    public void ReleaseUnqueued()
    {
        int delta = _fireAndForget ? -1 : -2;
        if (Interlocked.CompareExchange(ref _completed, 1, 0) == 0 &&
            Interlocked.Add(ref _refCount, delta) == 0 &&
            _isPooled)
        {
            ReturnToPool();
        }
    }

    ValueTaskSourceStatus IValueTaskSource<bool>.GetStatus(short token)
        => _core.GetStatus(token);

    void IValueTaskSource<bool>.OnCompleted(
        Action<object?> continuation,
        object? state,
        short token,
        ValueTaskSourceOnCompletedFlags flags)
        => _core.OnCompleted(continuation, state, token, flags);

    bool IValueTaskSource<bool>.GetResult(short token)
    {
        try
        {
            return _core.GetResult(token);
        }
        finally
        {
            ReleaseOwner();
        }
    }

    private void Initialize(
        TMessage message,
        bool isUrgent,
        CancellationToken cancellationToken,
        Func<bool>? externalCancelCheck,
        IOutboundCancellationSource? cancelSource,
        bool fireAndForget = false,
        IOutboundFailureSink? failureSink = null)
    {
        Message = message;
        IsUrgent = isUrgent;
        CancellationToken = cancellationToken;
        ExternalCancelCheck = externalCancelCheck;
        _cancelSource = cancelSource;
        _fireAndForget = fireAndForget;
        _failureSink = failureSink;
        _completionTask = null;
        Volatile.Write(ref _completed, 0);
        Volatile.Write(ref _refCount, fireAndForget ? 1 : 2);
    }

    private void ReleaseOwner()
    {
        if (Interlocked.Decrement(ref _refCount) == 0 && _isPooled)
        {
            ReturnToPool();
        }
    }

    private void ReturnToPool()
    {
        bool resetCore = !_fireAndForget;
        Message = default!;
        IsUrgent = false;
        CancellationToken = default;
        ExternalCancelCheck = null;
        _cancelSource = null;
        _failureSink = null;
        _fireAndForget = false;
        _completionTask = null;
        if (resetCore)
        {
            _core.Reset();
        }

        if (Interlocked.Increment(ref s_poolCount) <= MaxPoolSize)
        {
            s_pool.Push(this);
        }
        else
        {
            Interlocked.Decrement(ref s_poolCount);
        }
    }
}
