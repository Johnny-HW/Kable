namespace Kable.Gem.Limits;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

public sealed partial class GemLimitsManager
{
    private const byte VlaackOk = 0;
    private const byte VlaackError = 1;

    private const byte LvackUnknownVariable = 1;
    private const byte LvackDuplicateVariable = 3;
    private const byte LvackLimitValueError = 4;

    private const byte LimitAckUpperLessThanLower = 4;
    private const byte LimitAckIllegalFormat = 5;

    public SecsItem HandleS2F45(SecsItem? body) => HandleS2F45Core(body);

    public Task<SecsItem> HandleS2F45Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(HandleS2F45Core(body));
    }

    public SecsItem HandleS2F47(SecsItem? body) => HandleS2F47Core(body);

    public Task<SecsItem> HandleS2F47Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(HandleS2F47Core(body));
    }

    private SecsItem HandleS2F45Core(SecsItem? body)
    {
        SecsItem root = RequireList(body, 2, "S2F45");
        _ = ReadUInt32(root[0], "S2F45 DATAID");
        SecsItem vidEntries = RequireList(root[1], 0, "S2F45 variable list");

        if (vidEntries.Count == 0)
        {
            ClearAllLimits();
            return SecsItem.L(SecsItem.B(VlaackOk), SecsItem.L());
        }

        var seenVids = new HashSet<GemId>();
        var vidErrors = new List<SecsItem>();
        var pendingOps = new List<PendingVariableOp>();

        for (int i = 0; i < vidEntries.Count; i++)
        {
            SecsItem vidEntry = RequireList(vidEntries[i], 2, "S2F45 variable entry");
            GemId rawVid = GemIdCodec.Decode(vidEntry[0], "S2F45 VID");
            GemId vid = ResolveLimitVariableId(rawVid);
            SecsItem limitEntries = RequireList(vidEntry[1], 0, "S2F45 limit list");

            if (!seenVids.Add(vid))
            {
                vidErrors.Add(BuildVidError(rawVid, LvackDuplicateVariable, Array.Empty<SecsItem>()));
                continue;
            }

            if (_isValidVariableId is not null && !_isValidVariableId(vid))
            {
                vidErrors.Add(BuildVidError(rawVid, LvackUnknownVariable, Array.Empty<SecsItem>()));
                continue;
            }

            if (limitEntries.Count == 0)
            {
                pendingOps.Add(new PendingVariableOp(vid, ClearAll: true, []));
                continue;
            }

            var limitErrors = new List<SecsItem>();
            var limitOps = new List<PendingLimitOp>(limitEntries.Count);

            for (int j = 0; j < limitEntries.Count; j++)
            {
                SecsItem limitEntry = RequireList(limitEntries[j], 2, "S2F45 limit entry");
                byte limitId = ReadLimitId(limitEntry[0], "S2F45 LIMITID");
                SecsItem bounds = RequireList(limitEntry[1], 0, "S2F45 bounds");

                if (bounds.Count == 0)
                {
                    limitOps.Add(new PendingLimitOp(limitId, Delete: true, Definition: null, Upper: null, Lower: null));
                    continue;
                }

                if (bounds.Count != 2)
                {
                    throw new FormatException("S2F45 limit bounds must be L,0 or L,2.");
                }

                SecsItem upperItem = bounds[0];
                SecsItem lowerItem = bounds[1];

                if (!TryReadDouble(upperItem, out double upper) || !TryReadDouble(lowerItem, out double lower)
                    || double.IsNaN(upper) || double.IsNaN(lower))
                {
                    limitErrors.Add(SecsItem.L(SecsItem.B(limitId), SecsItem.B(LimitAckIllegalFormat)));
                    continue;
                }

                if (upper < lower)
                {
                    limitErrors.Add(SecsItem.L(SecsItem.B(limitId), SecsItem.B(LimitAckUpperLessThanLower)));
                    continue;
                }

                var def = new GemLimitDefinition(vid, limitId, upperItem, lowerItem, Enabled: true);
                limitOps.Add(new PendingLimitOp(limitId, Delete: false, def, upper, lower));
            }

            if (limitErrors.Count > 0)
            {
                vidErrors.Add(BuildVidError(vid, LvackLimitValueError, limitErrors));
            }
            else
            {
                pendingOps.Add(new PendingVariableOp(vid, ClearAll: false, limitOps));
            }
        }

        if (vidErrors.Count > 0)
        {
            return SecsItem.L(SecsItem.B(VlaackError), SecsItem.List(vidErrors));
        }

        ApplyPendingOperations(pendingOps);
        return SecsItem.L(SecsItem.B(VlaackOk), SecsItem.L());
    }

    private void ApplyPendingOperations(List<PendingVariableOp> operations)
    {
        lock (_sync)
        {
            foreach (PendingVariableOp op in operations)
            {
                if (op.ClearAll)
                {
                    ClearVariableLocked(op.Vid);
                    continue;
                }

                foreach (PendingLimitOp limitOp in op.Limits)
                {
                    if (limitOp.Delete)
                    {
                        _limits.Remove((op.Vid, limitOp.LimitId));
                    }
                    else
                    {
                        _limits[(op.Vid, limitOp.LimitId)] = new LimitEntry(
                            limitOp.Definition!,
                            limitOp.Upper,
                            limitOp.Lower,
                            GemLimitZone.Undefined);
                    }
                }
            }
        }
    }

    private SecsItem HandleS2F47Core(SecsItem? body)
    {
        SecsItem requestList = RequireList(body, 0, "S2F47");
        GemId[] requestedVids = new GemId[requestList.Count];
        for (int i = 0; i < requestedVids.Length; i++)
        {
            requestedVids[i] = GemIdCodec.Decode(requestList[i], "S2F47 VID");
        }

        lock (_sync)
        {
            GemId[] targetVids = requestedVids.Length == 0
                ? _limits.Keys.Select(static k => k.Vid).Distinct().OrderBy(static v => v).ToArray()
                : requestedVids;

            var responses = new SecsItem[targetVids.Length];
            for (int i = 0; i < targetVids.Length; i++)
            {
                GemId rawVid = targetVids[i];
                GemId vid = ResolveLimitVariableIdLocked(rawVid);
                GemLimitDefinition[] defs = _limits.Values
                    .Where(e => e.Definition.VariableId == vid)
                    .OrderBy(static e => e.Definition.LimitId)
                    .Select(static e => e.Definition)
                    .ToArray();

                if (defs.Length == 0)
                {
                    responses[i] = SecsItem.L(GemIdCodec.Encode(rawVid, _dialect.IdFormat), SecsItem.L());
                    continue;
                }

                SecsItem limitItems = SecsItem.List(defs.Select(static d =>
                    SecsItem.L(
                        SecsItem.B(d.LimitId),
                        d.UpperDeadband ?? SecsItem.F8(double.MaxValue),
                        d.LowerDeadband ?? SecsItem.F8(double.MinValue))));

                responses[i] = SecsItem.L(
                    GemIdCodec.Encode(vid, _dialect.IdFormat),
                    SecsItem.L(
                        SecsItem.A(string.Empty),
                        SecsItem.F8(double.MinValue),
                        SecsItem.F8(double.MaxValue),
                        limitItems));
            }

            return SecsItem.List(responses);
        }
    }

    private GemId ResolveLimitVariableId(GemId vid)
    {
        if (_isValidVariableId is not null)
        {
            return GemIdCodec.Resolve(vid, _dialect.IdFormat, _isValidVariableId);
        }

        lock (_sync)
        {
            return ResolveLimitVariableIdLocked(vid);
        }
    }

    private GemId ResolveLimitVariableIdLocked(GemId vid)
        => GemIdCodec.Resolve(
            vid,
            _dialect.IdFormat,
            candidate => _limits.Keys.Any(k => k.Vid == candidate));

    private readonly record struct PendingVariableOp(GemId Vid, bool ClearAll, List<PendingLimitOp> Limits);

    private readonly record struct PendingLimitOp(
        byte LimitId,
        bool Delete,
        GemLimitDefinition? Definition,
        double? Upper,
        double? Lower);
}
