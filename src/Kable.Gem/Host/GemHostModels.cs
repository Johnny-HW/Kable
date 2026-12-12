namespace Kable.Gem.Host;

using System;
using System.Collections.Generic;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Event payload raised when the equipment initiates S1F13 Establish Communications Request.
/// </summary>
public sealed record GemHostEstablishCommEventArgs(
    string ModelName,
    string SoftwareRevision,
    HsmsMessage RawMessage);

/// <summary>
/// Single decoded report entry inside an equipment S6F11 Event Report.
/// </summary>
public sealed record GemHostReportData(
    GemId Rptid,
    IReadOnlyList<SecsItem> Values);

/// <summary>
/// Event payload raised when the equipment sends an S6F11 Event Report.
/// </summary>
public sealed record GemHostEventReport(
    uint DataId,
    GemId Ceid,
    IReadOnlyList<GemHostReportData> Reports,
    HsmsMessage RawMessage);

/// <summary>
/// Event payload raised when the equipment sends an S5F1 Alarm Report.
/// </summary>
public sealed record GemHostAlarmReport(
    byte Alcd,
    bool IsSet,
    GemId AlarmId,
    string Text,
    HsmsMessage RawMessage);

/// <summary>
/// Event payload raised when the equipment sends an S10F1 Terminal Request.
/// </summary>
public sealed record GemHostTerminalRequest(
    byte TerminalId,
    string Text,
    HsmsMessage RawMessage);

/// <summary>
/// Event payload raised when the equipment returns an S9Fx error message.
/// </summary>
public sealed record GemHostS9Error(
    byte Function,
    HsmsHeader? OffendingHeader,
    ReadOnlyMemory<byte> RawHeaderBytes,
    HsmsMessage RawMessage);

/// <summary>
/// Result of a host-initiated S1F13/S1F14 Establish Communications transaction.
/// </summary>
public sealed record GemEstablishCommResult(
    byte CommAck,
    string ModelName,
    string SoftwareRevision)
{
    public bool Accepted => CommAck == 0;
}

/// <summary>
/// Result of a host-initiated S1F1/S1F2 Are You There transaction.
/// </summary>
public sealed record GemAreYouThereResult(
    string ModelName,
    string SoftwareRevision);

/// <summary>
/// Status variable metadata returned by S1F11/S1F12.
/// </summary>
public sealed record GemHostVariableInfo(
    GemId Id,
    string Name,
    string Units);

/// <summary>
/// Stream-level rejection details returned inside S2F44.
/// </summary>
public sealed record GemSpoolStreamAck(
    byte Stream,
    byte StrAck,
    IReadOnlyList<byte> Functions);

/// <summary>
/// Result of a host-initiated S2F43/S2F44 spooling configuration request.
/// </summary>
public sealed record GemSpoolConfigResult(
    byte RspAck,
    IReadOnlyList<GemSpoolStreamAck> StreamErrors)
{
    public bool Accepted => RspAck == 0;
}

/// <summary>
/// Collection event metadata returned by S1F23/S1F24.
/// </summary>
public sealed record GemHostEventInfo(
    GemId Ceid,
    string Name,
    IReadOnlyList<GemId> VariableIds);

/// <summary>
/// Event payload raised when the equipment sends an S6F1 Trace Data Send report.
/// </summary>
public sealed record GemHostTraceData(
    GemId Trid,
    uint SampleNumber,
    string SampleTime,
    IReadOnlyList<SecsItem> Values,
    HsmsMessage RawMessage);

/// <summary>
/// Annotated variable entry (<c>[VID, V]</c>) inside an S6F13/S6F18/S6F22 payload.
/// </summary>
public sealed record GemHostAnnotatedVariable(
    GemId Vid,
    SecsItem Value);

/// <summary>
/// Single decoded annotated report entry inside an S6F13/S6F18 payload.
/// </summary>
public sealed record GemHostAnnotatedReportData(
    GemId Rptid,
    IReadOnlyList<GemHostAnnotatedVariable> Variables);

/// <summary>
/// Decoded S6F13/S6F18 Annotated Event Report payload.
/// </summary>
public sealed record GemHostAnnotatedEventReport(
    uint DataId,
    GemId Ceid,
    IReadOnlyList<GemHostAnnotatedReportData> Reports,
    HsmsMessage RawMessage);

/// <summary>
/// Single decoded dataset entry inside an equipment S6F3 Discrete Variable Data Send report.
/// </summary>
public sealed record GemHostDiscreteDataSet(
    GemId Dsid,
    IReadOnlyList<SecsItem> Values);

/// <summary>
/// Recorded payload and event arguments for an equipment S6F3 Discrete Variable Data Send message.
/// </summary>
public sealed record GemHostDiscreteVariableData(
    uint DataId,
    GemId Ceid,
    IReadOnlyList<GemHostDiscreteDataSet> DataSets,
    HsmsMessage RawMessage);

/// <summary>
/// Recorded payload and event arguments for an equipment S6F9 Formatted Variable Send message.
/// </summary>
public sealed record GemHostFormattedVariableData(
    byte Pfcd,
    uint DataId,
    GemId Ceid,
    IReadOnlyList<SecsItem> DataSets,
    HsmsMessage RawMessage);
