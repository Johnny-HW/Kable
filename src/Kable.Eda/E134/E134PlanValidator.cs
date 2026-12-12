namespace Kable.Eda.E134;

using System;
using System.Collections.Generic;
using Kable.Eda.E132;

internal static class E134PlanValidator
{
    public static bool ValidatePlan(E134DataCollectionPlan plan, TimeSpan minSamplingInterval, out string? error)
    {
        if (string.IsNullOrWhiteSpace(plan.PlanId) || string.IsNullOrWhiteSpace(plan.Name))
        {
            error = "PlanId and Name are required.";
            return false;
        }

        if (plan.TraceRequests is { Count: > 0 })
        {
            for (int i = 0; i < plan.TraceRequests.Count; i++)
            {
                E134TraceRequest tr = plan.TraceRequests[i];
                if (string.IsNullOrWhiteSpace(tr.TraceId) ||
                    tr.ParameterIds.Count == 0 ||
                    tr.SamplingInterval < minSamplingInterval ||
                    tr.ReportGroupSize < 1 ||
                    tr.TotalSamples < 0)
                {
                    error = $"Invalid TraceRequest '{tr.TraceId}'.";
                    return false;
                }
            }
        }

        error = null;
        return true;
    }

    public static bool TryAuthorizeControl(
        E132SessionManager sessions,
        string sessionId,
        E132Role requiredRole,
        out E132Session? session,
        out E134PlanResult? error)
    {
        if (sessions.TryAuthorize(sessionId, requiredRole, out session, out E132RejectReason reason))
        {
            error = null;
            return true;
        }

        E134StatusCode status = reason == E132RejectReason.SessionExpired
            ? E134StatusCode.SessionExpired
            : E134StatusCode.Unauthorized;
        error = new E134PlanResult(false, status, $"Authorization failed: {reason}.");
        return false;
    }

    public static void RequireAuthorizedRead(E132SessionManager sessions, string sessionId)
    {
        if (!sessions.TryAuthorize(sessionId, E132Role.ReadOnly, out _, out E132RejectReason reason))
        {
            throw new E134UnauthorizedException(reason, $"Read/subscribe authorization failed: {reason}.");
        }
    }

    public static IReadOnlyList<E134ParameterSample> CollectEventParameters(
        IReadOnlyList<string>? requestedIds,
        IReadOnlyDictionary<string, E134ParameterSample>? overrides,
        Func<string, E134ParameterSample?> sampleParameter)
    {
        if (requestedIds is null || requestedIds.Count == 0)
        {
            if (overrides is null || overrides.Count == 0)
            {
                return [];
            }

            List<E134ParameterSample> overrideList = new(overrides.Count);
            foreach (E134ParameterSample sample in overrides.Values)
            {
                overrideList.Add(sample);
            }

            return overrideList;
        }

        E134ParameterSample[] samples = new E134ParameterSample[requestedIds.Count];
        for (int i = 0; i < requestedIds.Count; i++)
        {
            string id = requestedIds[i];
            if (overrides is not null && overrides.TryGetValue(id, out E134ParameterSample? overrideSample))
            {
                samples[i] = overrideSample;
            }
            else
            {
                samples[i] = sampleParameter(id) ?? new E134ParameterSample(id, null);
            }
        }

        return samples;
    }
}
