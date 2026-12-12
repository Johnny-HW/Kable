namespace Kable.Eda.E134;

using System;
using System.Collections.Generic;

internal static class E134TriggerDispatcher
{
    public static void DispatchEvent(
        IEnumerable<E134PlanEntry> plans,
        object sync,
        TimeProvider timeProvider,
        Func<string, E134ParameterSample?> sampleParameter,
        Action<E134DataCollectionReport> emitReport,
        string eventId,
        IReadOnlyDictionary<string, E134ParameterSample>? parameterOverrides)
    {
        List<(string PlanId, E134EventRequest Request)> matches = [];
        lock (sync)
        {
            foreach (E134PlanEntry entry in plans)
            {
                if (entry.State != E134PlanState.Active || entry.Plan.EventRequests is null)
                {
                    continue;
                }

                for (int i = 0; i < entry.Plan.EventRequests.Count; i++)
                {
                    E134EventRequest req = entry.Plan.EventRequests[i];
                    if (string.Equals(req.EventId, "*", StringComparison.Ordinal) ||
                        string.Equals(req.EventId, eventId, StringComparison.Ordinal))
                    {
                        matches.Add((entry.Plan.PlanId, req));
                    }
                }
            }
        }

        if (matches.Count == 0)
        {
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        for (int i = 0; i < matches.Count; i++)
        {
            (string planId, E134EventRequest req) = matches[i];
            IReadOnlyList<E134ParameterSample> samples = E134PlanValidator.CollectEventParameters(
                req.ParameterIds,
                parameterOverrides,
                sampleParameter);
            emitReport(new E134DataCollectionReport(planId, E134ReportKind.Event, now, eventId, EventParameters: samples));
        }
    }

    public static void DispatchException(
        IEnumerable<E134PlanEntry> plans,
        object sync,
        TimeProvider timeProvider,
        Action<E134DataCollectionReport> emitReport,
        string exceptionId,
        string message,
        int severityCode,
        bool isActive)
    {
        List<string> matchingPlanIds = [];
        lock (sync)
        {
            foreach (E134PlanEntry entry in plans)
            {
                if (entry.State != E134PlanState.Active || entry.Plan.ExceptionRequests is null)
                {
                    continue;
                }

                for (int i = 0; i < entry.Plan.ExceptionRequests.Count; i++)
                {
                    E134ExceptionRequest req = entry.Plan.ExceptionRequests[i];
                    bool idMatches = string.IsNullOrEmpty(req.ExceptionId) ||
                                     string.Equals(req.ExceptionId, "*", StringComparison.Ordinal) ||
                                     string.Equals(req.ExceptionId, exceptionId, StringComparison.Ordinal);
                    if (idMatches && (isActive || req.IncludeCleared))
                    {
                        matchingPlanIds.Add(entry.Plan.PlanId);
                        break;
                    }
                }
            }
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        for (int i = 0; i < matchingPlanIds.Count; i++)
        {
            emitReport(new E134DataCollectionReport(
                matchingPlanIds[i],
                E134ReportKind.Exception,
                now,
                exceptionId,
                SeverityCode: severityCode,
                ExceptionMessage: message,
                IsExceptionActive: isActive));
        }
    }
}

internal sealed class E134PlanEntry(E134DataCollectionPlan plan, string ownerClientId, DateTimeOffset createdAt)
{
    public E134DataCollectionPlan Plan { get; } = plan;
    public string OwnerClientId { get; } = ownerClientId;
    public DateTimeOffset CreatedAt { get; } = createdAt;
    public E134PlanState State { get; set; } = E134PlanState.Defined;
    public DateTimeOffset? ActivatedAt { get; set; }
    public List<E134TraceRunner> Runners { get; } = [];

    public E134PlanStatus ToStatus()
        => new(Plan.PlanId, Plan.Name, State, OwnerClientId, CreatedAt, ActivatedAt);
}
