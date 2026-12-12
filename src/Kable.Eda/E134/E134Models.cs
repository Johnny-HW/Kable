namespace Kable.Eda.E134;

using System;
using System.Collections.Generic;
using Kable.Eda.E132;

/// <summary>
/// Lifecycle state of a SEMI E134 Data Collection Plan (DCP).
/// </summary>
public enum E134PlanState
{
    Defined = 0,
    Active = 1,
    Inactive = 2
}

/// <summary>
/// Status code returned by E134 DCP management operations.
/// </summary>
public enum E134StatusCode
{
    Ok = 0,
    Unauthorized = 1,
    SessionExpired = 2,
    PlanAlreadyExists = 3,
    PlanNotFound = 4,
    PlanActive = 5,
    InvalidRequest = 6,
    MaxActivePlansReached = 7
}

/// <summary>
/// Kind of report emitted by an active E134 Data Collection Plan.
/// </summary>
public enum E134ReportKind
{
    Trace = 0,
    Event = 1,
    Exception = 2
}

/// <summary>
/// Periodic trace sampling request inside an E134 Data Collection Plan.
/// </summary>
public sealed record E134TraceRequest(
    string TraceId,
    IReadOnlyList<string> ParameterIds,
    TimeSpan SamplingInterval,
    int ReportGroupSize = 1,
    int TotalSamples = 0);

/// <summary>
/// Event-triggered data collection request inside an E134 Data Collection Plan.
/// </summary>
public sealed record E134EventRequest(
    string EventId,
    IReadOnlyList<string>? ParameterIds = null);

/// <summary>
/// Exception (alarm) notification request inside an E134 Data Collection Plan.
/// </summary>
public sealed record E134ExceptionRequest(
    string? ExceptionId = null,
    bool IncludeCleared = true);

/// <summary>
/// Declarative SEMI E134 Data Collection Plan (DCP) specification.
/// </summary>
public sealed record E134DataCollectionPlan(
    string PlanId,
    string Name,
    IReadOnlyList<E134TraceRequest>? TraceRequests = null,
    IReadOnlyList<E134EventRequest>? EventRequests = null,
    IReadOnlyList<E134ExceptionRequest>? ExceptionRequests = null);

/// <summary>
/// Single sampled parameter value included in an E134 report.
/// </summary>
public sealed record E134ParameterSample(
    string ParameterId,
    string? Value,
    string? DataType = null);

/// <summary>
/// Timestamped trace sample slice containing one sample across all requested parameters.
/// </summary>
public sealed record E134TraceSample(
    int SampleNumber,
    DateTimeOffset Timestamp,
    IReadOnlyList<E134ParameterSample> Values);

/// <summary>
/// Streamed SEMI E134 Data Collection Report produced by trace, event, or exception triggers.
/// </summary>
public sealed record E134DataCollectionReport(
    string PlanId,
    E134ReportKind Kind,
    DateTimeOffset Timestamp,
    string SourceId,
    IReadOnlyList<E134TraceSample>? TraceSamples = null,
    IReadOnlyList<E134ParameterSample>? EventParameters = null,
    int? SeverityCode = null,
    string? ExceptionMessage = null,
    bool? IsExceptionActive = null);

/// <summary>
/// Runtime status snapshot of a registered E134 Data Collection Plan.
/// </summary>
public sealed record E134PlanStatus(
    string PlanId,
    string Name,
    E134PlanState State,
    string OwnerClientId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt);

/// <summary>
/// Result of an E134 Data Collection Plan lifecycle operation.
/// </summary>
public sealed record E134PlanResult(
    bool Succeeded,
    E134StatusCode StatusCode,
    string? Message = null,
    E134PlanStatus? Plan = null);

/// <summary>
/// Exception raised when an E134 read or subscription operation fails E132 session authorization.
/// </summary>
public sealed class E134UnauthorizedException : UnauthorizedAccessException
{
    public E134UnauthorizedException(E132RejectReason rejectReason, string message)
        : base(message)
    {
        RejectReason = rejectReason;
    }

    public E132RejectReason RejectReason { get; }
}

/// <summary>
/// Configuration options for <see cref="E134DataCollectionManager"/>.
/// </summary>
public sealed class E134Options
{
    public int MaxActivePlans { get; set; } = 64;
    public int ReportChannelCapacity { get; set; } = 1024;
    public TimeSpan MinSamplingInterval { get; set; } = TimeSpan.FromMilliseconds(10);
    public TimeProvider? TimeProvider { get; set; }

    public void Validate()
        => ValidateValues(MaxActivePlans, ReportChannelCapacity, MinSamplingInterval);

    private static void ValidateValues(
        int maxActivePlans,
        int reportChannelCapacity,
        TimeSpan minSamplingInterval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxActivePlans, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(reportChannelCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(minSamplingInterval, TimeSpan.Zero);
    }
}
