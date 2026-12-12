namespace Kable.Gem.Trace;

using System;
using System.Collections.Generic;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E5 Trace Initialize Acknowledge (<c>TIAACK</c>) codes returned by S2F24.
/// </summary>
public enum GemTraceAck : byte
{
    Ok = 0,
    TooManySvids = 1,
    TooManyTraces = 2,
    InvalidPeriod = 3,
    UnknownSvid = 4,
    InvalidRepgsz = 5
}

/// <summary>
/// Configuration for a SEMI E30 periodic FDC trace session initiated via S2F23.
/// </summary>
public sealed record GemTraceDefinition(
    GemId Trid,
    TimeSpan Period,
    uint TotalSamples,
    uint ReportingGroupSize,
    IReadOnlyList<GemId> Svids);

/// <summary>
/// Single periodic sample captured for an active FDC trace.
/// </summary>
public sealed record GemTraceSample(
    GemId Trid,
    uint SampleNumber,
    string SampleTime,
    IReadOnlyList<SecsItem> Values);
