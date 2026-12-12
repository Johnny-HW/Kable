namespace Kable.Gem.Host;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

public sealed partial class GemHostSimulator
{
    public async Task<GemEstablishCommResult> EstablishCommAsync(CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(1, 13, SecsItem.L(), ct).ConfigureAwait(false);
        var root = RequireList(reply.DecodeBody(), 2, "S1F14");
        byte commAck = ReadByte(root[0]);
        var eqInfo = RequireList(root[1], 0, "S1F14.EquipmentInfo");
        string mdln = eqInfo.Count >= 1 ? eqInfo[0].GetString() : string.Empty;
        string softRev = eqInfo.Count >= 2 ? eqInfo[1].GetString() : string.Empty;
        return new GemEstablishCommResult(commAck, mdln, softRev);
    }

    public async Task<GemAreYouThereResult> AreYouThereAsync(CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(1, 1, body: null, ct).ConfigureAwait(false);
        var root = RequireList(reply.DecodeBody(), 0, "S1F2");
        string mdln = root.Count >= 1 ? root[0].GetString() : string.Empty;
        string softRev = root.Count >= 2 ? root[1].GetString() : string.Empty;
        return new GemAreYouThereResult(mdln, softRev);
    }

    public async Task<byte> RequestOfflineAsync(CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(1, 15, body: null, ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S1F16"));
    }

    public async Task<byte> RequestOnlineAsync(CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(1, 17, body: null, ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S1F18"));
    }

    public async Task<IReadOnlyList<SecsItem>> RequestStatusVariablesAsync(
        IReadOnlyList<GemId>? svids = null,
        CancellationToken ct = default)
    {
        var body = BuildIdList(svids);
        var reply = await SendRequiredAsync(1, 3, body, ct).ConfigureAwait(false);
        return RequireList(reply.DecodeBody(), 0, "S1F4").Items;
    }

    public async Task<IReadOnlyList<GemHostVariableInfo>> RequestSvNamelistAsync(
        IReadOnlyList<GemId>? svids = null,
        CancellationToken ct = default)
    {
        var body = BuildIdList(svids);
        var reply = await SendRequiredAsync(1, 11, body, ct).ConfigureAwait(false);
        return ParseVariableNamelist(reply.DecodeBody(), "S1F12");
    }

    public async Task<IReadOnlyList<SecsItem>> RequestEcAsync(
        IReadOnlyList<GemId>? ecids = null,
        CancellationToken ct = default)
    {
        var body = BuildIdList(ecids);
        var reply = await SendRequiredAsync(2, 13, body, ct).ConfigureAwait(false);
        return RequireList(reply.DecodeBody(), 0, "S2F14").Items;
    }

    public async Task<byte> SendEcAsync(
        IEnumerable<KeyValuePair<GemId, SecsItem>> values,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var entries = new List<SecsItem>();
        foreach (var kvp in values)
        {
            ArgumentNullException.ThrowIfNull(kvp.Value, nameof(values));
            entries.Add(SecsItem.L(GemIdCodec.Encode(kvp.Key, Dialect.IdFormat), kvp.Value));
        }

        var reply = await SendRequiredAsync(2, 15, SecsItem.List(entries), ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S2F16"));
    }

    public async Task<byte> DefineReportAsync(
        uint dataId,
        IReadOnlyList<GemReportDefinition> reports,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reports);
        var reportItems = new SecsItem[reports.Count];
        for (int i = 0; i < reports.Count; i++)
        {
            var r = reports[i];
            reportItems[i] = SecsItem.L(GemIdCodec.Encode(r.Rptid, Dialect.IdFormat), BuildIdList(r.VariableIds));
        }

        var body = SecsItem.L(SecsItem.U4(dataId), SecsItem.L(reportItems));
        var reply = await SendRequiredAsync(2, 33, body, ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S2F34"));
    }

    public async Task<byte> LinkEventReportAsync(
        uint dataId,
        IEnumerable<KeyValuePair<GemId, IReadOnlyList<GemId>>> ceidToRptids,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ceidToRptids);
        var links = new List<SecsItem>();
        foreach (var kvp in ceidToRptids)
        {
            links.Add(SecsItem.L(GemIdCodec.Encode(kvp.Key, Dialect.IdFormat), BuildIdList(kvp.Value)));
        }

        var body = SecsItem.L(SecsItem.U4(dataId), SecsItem.List(links));
        var reply = await SendRequiredAsync(2, 35, body, ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S2F36"));
    }

    public async Task<byte> EnableEventsAsync(
        bool enable,
        IReadOnlyList<GemId>? ceids = null,
        CancellationToken ct = default)
    {
        var body = SecsItem.L(SecsItem.Bool(enable), BuildIdList(ceids));
        var reply = await SendRequiredAsync(2, 37, body, ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S2F38"));
    }

    public async Task<GemRemoteCommandResult> SendRemoteCommandAsync(
        string command,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        var paramItems = new List<SecsItem>();
        if (parameters is not null)
        {
            foreach (var kvp in parameters)
            {
                ArgumentNullException.ThrowIfNull(kvp.Value, nameof(parameters));
                paramItems.Add(SecsItem.L(SecsItem.A(kvp.Key), kvp.Value));
            }
        }

        var body = SecsItem.L(SecsItem.A(command), SecsItem.List(paramItems));
        var reply = await SendRequiredAsync(2, 41, body, ct).ConfigureAwait(false);
        var root = RequireList(reply.DecodeBody(), 2, "S2F42");
        var hcack = (GemHcack)ReadByte(root[0]);
        var errors = ParseParameterAcks(RequireList(root[1], 0, "S2F42.Parameters").Items);
        return new GemRemoteCommandResult(hcack, errors);
    }

    public async Task<GemSpoolConfigResult> ConfigureSpoolingAsync(
        IReadOnlyList<(byte Stream, IReadOnlyList<byte> Functions)>? streamFunctions = null,
        CancellationToken ct = default)
    {
        var items = new List<SecsItem>();
        if (streamFunctions is not null)
        {
            foreach (var (stream, functions) in streamFunctions)
            {
                var fnItems = new SecsItem[functions.Count];
                for (int i = 0; i < functions.Count; i++)
                {
                    fnItems[i] = SecsItem.U1(functions[i]);
                }

                items.Add(SecsItem.L(SecsItem.U1(stream), SecsItem.L(fnItems)));
            }
        }

        var reply = await SendRequiredAsync(2, 43, SecsItem.List(items), ct).ConfigureAwait(false);
        var root = RequireList(reply.DecodeBody(), 2, "S2F44");
        byte rspAck = ReadByte(root[0]);
        var errorList = RequireList(root[1], 0, "S2F44.Errors").Items;
        return new GemSpoolConfigResult(rspAck, ParseSpoolStreamAcks(errorList));
    }

    public async Task<byte> EnableAlarmsAsync(bool enable, GemId? alid = null, CancellationToken ct = default)
    {
        byte aled = enable ? (byte)0x80 : (byte)0x00;
        SecsItem alidItem = alid.HasValue
            ? GemIdCodec.Encode(alid.Value, Dialect.IdFormat)
            : SecsItem.U4();
        var reply = await SendRequiredAsync(5, 3, SecsItem.L(SecsItem.B(aled), alidItem), ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S5F4"));
    }

    public async Task<byte> PurgeOrTransmitSpoolAsync(byte rsdc, CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(6, 23, SecsItem.U1(rsdc), ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S6F24"));
    }

    public async Task<byte> DownloadRecipeAsync(
        string ppid,
        ReadOnlyMemory<byte> body,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(ppid);
        var reply = await SendRequiredAsync(7, 3, SecsItem.L(SecsItem.A(ppid), SecsItem.B(body)), ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S7F4"));
    }

    public async Task<GemRecipe?> UploadRecipeAsync(string ppid, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(ppid);
        var reply = await SendRequiredAsync(7, 5, SecsItem.A(ppid), ct).ConfigureAwait(false);
        var root = RequireList(reply.DecodeBody(), 0, "S7F6");
        if (root.Count == 0)
        {
            return null;
        }

        if (root.Count < 2)
        {
            throw new ProtocolViolationException("S7F6 must contain 0 or 2 items.");
        }

        return new GemRecipe(root[0].GetString(), root[1].GetMemory());
    }

    public async Task<byte> SendTerminalDisplayAsync(byte terminalId, string text, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        var reply = await SendRequiredAsync(10, 3, SecsItem.L(SecsItem.B(terminalId), SecsItem.A(text)), ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S10F4"));
    }

    private async Task<HsmsMessage> SendRequiredAsync(byte stream, byte function, SecsItem? body, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var reply = await _client.SendPrimaryAsync(stream, function, body, replyExpected: true, ct).ConfigureAwait(false);
        return reply ?? throw new ProtocolViolationException($"Expected secondary reply for S{stream}F{function} but received null.");
    }

    private void HandleDiscreteVariableData(HsmsMessage message)
    {
        var body = RequireList(message.DecodeBody(), 3, "S6F3");
        uint dataId = ReadUInt32(body[0]);
        GemId ceid = GemIdCodec.Decode(body[1], "S6F3 CEID");
        var dsItems = RequireList(body[2], 0, "S6F3.DataSets").Items;
        var dataSets = new GemHostDiscreteDataSet[dsItems.Count];
        for (int i = 0; i < dsItems.Count; i++)
        {
            var entry = RequireList(dsItems[i], 2, "S6F3.DataSet");
            GemId dsid = GemIdCodec.Decode(entry[0], "S6F3 DSID");
            var values = RequireList(entry[1], 0, "S6F3.Values").Items;
            dataSets[i] = new GemHostDiscreteDataSet(dsid, values);
        }

        var report = new GemHostDiscreteVariableData(dataId, ceid, dataSets, message);
        _receivedDiscreteData.Enqueue(report);
        DiscreteDataReceived?.Invoke(this, report);
    }

    private void HandleFormattedVariableData(HsmsMessage message)
    {
        var body = RequireList(message.DecodeBody(), 4, "S6F9");
        byte pfcd = ReadByte(body[0]);
        uint dataId = ReadUInt32(body[1]);
        GemId ceid = GemIdCodec.Decode(body[2], "S6F9 CEID");
        var dataSets = RequireList(body[3], 0, "S6F9.DataSets").Items;

        var report = new GemHostFormattedVariableData(pfcd, dataId, ceid, dataSets, message);
        _receivedFormattedData.Enqueue(report);
        FormattedDataReceived?.Invoke(this, report);
    }
}
