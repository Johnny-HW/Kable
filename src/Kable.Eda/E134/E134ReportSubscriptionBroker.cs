namespace Kable.Eda.E134;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using Kable.Eda.E132;

/// <summary>
/// Thread-safe fan-out broker streaming <see cref="E134DataCollectionReport"/> payloads to authorized subscribers.
/// </summary>
internal sealed class E134ReportSubscriptionBroker
{
    private readonly object _sync = new();
    private readonly int _capacity;
    private readonly List<Subscription> _subscriptions = [];
    private bool _completed;

    public E134ReportSubscriptionBroker(int capacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    public IAsyncEnumerable<E134DataCollectionReport> SubscribeAsync(
        string sessionId,
        string? planId,
        CancellationToken ct = default)
    {
        var channel = Channel.CreateBounded<E134DataCollectionReport>(new BoundedChannelOptions(_capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        var sub = new Subscription(sessionId, planId, channel);
        lock (_sync)
        {
            if (_completed)
            {
                _ = channel.Writer.TryComplete();
            }
            else
            {
                _subscriptions.Add(sub);
            }
        }

        return ReadSubscriptionAsync(sub, ct);
    }

    private async IAsyncEnumerable<E134DataCollectionReport> ReadSubscriptionAsync(
        Subscription sub,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        try
        {
            await foreach (E134DataCollectionReport report in sub.Channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return report;
            }
        }
        finally
        {
            lock (_sync)
            {
                _ = _subscriptions.Remove(sub);
            }

            _ = sub.Channel.Writer.TryComplete();
        }
    }

    public void Publish(E134DataCollectionReport report, Func<string, E132RejectReason> checkSession)
    {
        List<Subscription> snapshot;
        lock (_sync)
        {
            if (_completed || _subscriptions.Count == 0)
            {
                return;
            }

            snapshot = [.. _subscriptions];
        }

        List<Subscription>? revoked = null;
        for (int i = 0; i < snapshot.Count; i++)
        {
            Subscription sub = snapshot[i];
            E132RejectReason reason = checkSession(sub.SessionId);
            if (reason != E132RejectReason.None)
            {
                revoked ??= [];
                revoked.Add(sub);
                _ = sub.Channel.Writer.TryComplete(
                    new E134UnauthorizedException(reason, $"Session '{sub.SessionId}' is no longer authorized ({reason})."));
                continue;
            }

            if (sub.PlanId is null || string.Equals(sub.PlanId, report.PlanId, StringComparison.Ordinal))
            {
                _ = sub.Channel.Writer.TryWrite(report);
            }
        }

        if (revoked is not null)
        {
            lock (_sync)
            {
                for (int i = 0; i < revoked.Count; i++)
                {
                    _ = _subscriptions.Remove(revoked[i]);
                }
            }
        }
    }

    public void CompleteAll()
    {
        List<Subscription> snapshot;
        lock (_sync)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            snapshot = [.. _subscriptions];
            _subscriptions.Clear();
        }

        for (int i = 0; i < snapshot.Count; i++)
        {
            _ = snapshot[i].Channel.Writer.TryComplete();
        }
    }

    private sealed class Subscription(string sessionId, string? planId, Channel<E134DataCollectionReport> channel)
    {
        public string SessionId { get; } = sessionId;
        public string? PlanId { get; } = planId;
        public Channel<E134DataCollectionReport> Channel { get; } = channel;
    }
}
