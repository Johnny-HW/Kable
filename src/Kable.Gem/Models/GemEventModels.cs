namespace Kable.Gem.Models;

using System.Collections.Generic;

/// <summary>
/// Definition for a SEMI E30 Collection Event (CEID).
/// </summary>
public sealed record GemEventDefinition(
    GemId Ceid,
    string Name,
    bool EnabledByDefault = true);

/// <summary>
/// Definition for a SEMI E30 Data Report (RPTID) mapped to variable IDs (VIDs).
/// </summary>
public sealed record GemReportDefinition(
    GemId Rptid,
    IReadOnlyList<GemId> VariableIds);
