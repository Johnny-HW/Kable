namespace Kable.Eda.E134;

using System;
using System.Collections.Generic;
using Kable.Eda.E132;

internal sealed class E134PlanRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, E134PlanEntry> _plans = new(StringComparer.Ordinal);

    public object SyncRoot => _sync;
    public IEnumerable<E134PlanEntry> Entries => _plans.Values;

    public E134PlanResult Define(E134DataCollectionPlan plan, string clientId, DateTimeOffset now)
    {
        lock (_sync)
        {
            if (_plans.ContainsKey(plan.PlanId))
            {
                return new E134PlanResult(false, E134StatusCode.PlanAlreadyExists, $"Plan '{plan.PlanId}' already exists.");
            }

            var entry = new E134PlanEntry(plan, clientId, now);
            _plans[plan.PlanId] = entry;
            return new E134PlanResult(true, E134StatusCode.Ok, Plan: entry.ToStatus());
        }
    }

    public E134PlanResult Activate(
        string planId,
        int maxActivePlans,
        TimeProvider timeProvider,
        Func<string, E134TraceRequest, E134TraceRunner> createRunner)
    {
        lock (_sync)
        {
            if (!_plans.TryGetValue(planId, out E134PlanEntry? entry))
            {
                return new E134PlanResult(false, E134StatusCode.PlanNotFound, $"Plan '{planId}' not found.");
            }

            if (entry.State == E134PlanState.Active)
            {
                return new E134PlanResult(true, E134StatusCode.Ok, Plan: entry.ToStatus());
            }

            if (CountActiveLocked() >= maxActivePlans)
            {
                return new E134PlanResult(
                    false,
                    E134StatusCode.MaxActivePlansReached,
                    $"Active DCP limit ({maxActivePlans}) reached.");
            }

            if (entry.Plan.TraceRequests is { Count: > 0 } traces)
            {
                for (int i = 0; i < traces.Count; i++)
                {
                    entry.Runners.Add(createRunner(entry.Plan.PlanId, traces[i]));
                }
            }

            entry.State = E134PlanState.Active;
            entry.ActivatedAt = timeProvider.GetUtcNow();
            return new E134PlanResult(true, E134StatusCode.Ok, Plan: entry.ToStatus());
        }
    }

    public bool TryDeactivate(string planId, out List<E134TraceRunner> runners, out E134PlanStatus? status)
    {
        lock (_sync)
        {
            if (!_plans.TryGetValue(planId, out E134PlanEntry? entry))
            {
                runners = [];
                status = null;
                return false;
            }

            runners = [.. entry.Runners];
            entry.Runners.Clear();
            entry.State = E134PlanState.Inactive;
            status = entry.ToStatus();
            return true;
        }
    }

    public bool TryDelete(string planId, out List<E134TraceRunner> runners, out E134PlanStatus? status)
    {
        lock (_sync)
        {
            if (!_plans.Remove(planId, out E134PlanEntry? entry))
            {
                runners = [];
                status = null;
                return false;
            }

            runners = [.. entry.Runners];
            entry.Runners.Clear();
            status = entry.ToStatus();
            return true;
        }
    }

    public E134DataCollectionPlan? GetPlan(string planId)
    {
        lock (_sync)
        {
            return _plans.TryGetValue(planId, out E134PlanEntry? entry) ? entry.Plan : null;
        }
    }

    public IReadOnlyList<E134PlanStatus> GetStatuses()
    {
        lock (_sync)
        {
            List<E134PlanStatus> result = new(_plans.Count);
            foreach (E134PlanEntry entry in _plans.Values)
            {
                result.Add(entry.ToStatus());
            }

            return result;
        }
    }

    public List<E134TraceRunner> DrainAllForDispose()
    {
        List<E134TraceRunner> runners = [];
        lock (_sync)
        {
            foreach (E134PlanEntry entry in _plans.Values)
            {
                runners.AddRange(entry.Runners);
                entry.Runners.Clear();
                entry.State = E134PlanState.Inactive;
            }
        }

        return runners;
    }

    private int CountActiveLocked()
    {
        int count = 0;
        foreach (E134PlanEntry entry in _plans.Values)
        {
            if (entry.State == E134PlanState.Active)
            {
                count++;
            }
        }

        return count;
    }
}
