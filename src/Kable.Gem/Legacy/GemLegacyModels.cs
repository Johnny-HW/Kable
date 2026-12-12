namespace Kable.Gem.Legacy;

using System.Collections.Generic;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Legacy remote command acknowledge codes (<c>CMDA</c>) returned by SEMI E5 S2F22.
/// </summary>
public enum GemCmda : byte
{
    Done = 0,
    DoesNotExist = 1,
    CannotPerformNow = 2,
    InvalidData = 3
}

/// <summary>
/// Discrete variable dataset entry for legacy SEMI E5 S6F3 (<c>[DSID, [DV...]]</c>).
/// </summary>
public sealed record GemDiscreteDataSet(GemId Dsid, IReadOnlyList<SecsItem> Values);
