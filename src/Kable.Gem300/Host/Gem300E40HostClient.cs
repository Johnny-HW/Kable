namespace Kable.Gem300.Host;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Host;
using Kable.Gem300.E40;
using Kable.Gem300.E94;
using Kable.Hsms.Secs2;

/// <summary>
/// Typed Host-side SEMI E40/E94 client helpers for Stream 16 (S16F5..S16F28) and ControlJob creation.
/// </summary>
public sealed class Gem300E40HostClient
{
    private readonly GemHostSimulator _gem;
    private readonly Gem300E39HostClient _e39;

    internal Gem300E40HostClient(GemHostSimulator gem, Gem300E39HostClient e39)
    {
        _gem = gem ?? throw new ArgumentNullException(nameof(gem));
        _e39 = e39 ?? throw new ArgumentNullException(nameof(e39));
    }

    public Task<Gem300HostJobAckResult> SendProcessJobCommandAsync(
        uint dataId,
        string processJobId,
        E40ProcessJobCommand command,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processJobId);

        SecsItem body = SecsItem.L(
            SecsItem.U4(dataId),
            SecsItem.A(processJobId),
            SecsItem.U1((byte)command),
            Gem300HostCodec.EncodePairs(parameters));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 16,
            function: 5,
            body,
            Gem300HostReplyDecoder.DecodeJobAck,
            ct);
    }

    public Task<Gem300HostJobAckResult> CreateProcessJobAsync(
        E40ProcessJobCreateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        SecsItem body = Gem300HostCodec.EncodeProcessJobDefinition(request, includeDataId: true);
        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 16,
            function: 11,
            body,
            Gem300HostReplyDecoder.DecodeJobAck,
            ct);
    }

    public Task<Gem300HostMultiJobAckResult> MultiCreateProcessJobsAsync(
        uint dataId,
        IReadOnlyList<E40ProcessJobCreateRequest> requests,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var items = new SecsItem[requests.Count];
        for (int i = 0; i < requests.Count; i++)
        {
            items[i] = Gem300HostCodec.EncodeProcessJobDefinition(requests[i], includeDataId: false);
        }

        SecsItem body = SecsItem.L(SecsItem.U4(dataId), SecsItem.L(items));
        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 16,
            function: 15,
            body,
            Gem300HostReplyDecoder.DecodeMultiJobAck,
            ct);
    }

    public Task<Gem300HostMultiJobAckResult> DequeueProcessJobsAsync(
        uint dataId,
        IReadOnlyList<string> jobIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(jobIds);

        SecsItem body = SecsItem.L(SecsItem.U4(dataId), Gem300HostCodec.EncodeStringList(jobIds));
        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 16,
            function: 17,
            body,
            Gem300HostReplyDecoder.DecodeMultiJobAck,
            ct);
    }

    public Task<IReadOnlyList<Gem300HostProcessJobSummary>> GetAllProcessJobsAsync(CancellationToken ct = default)
        => Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 16,
            function: 19,
            body: null,
            Gem300HostReplyDecoder.DecodeProcessJobSummaries,
            ct);

    public Task<uint> GetRemainingSpaceAsync(CancellationToken ct = default)
        => Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 16,
            function: 21,
            body: null,
            Gem300HostReplyDecoder.DecodeRemainingSpace,
            ct);

    public Task<Gem300HostJobAckResult> SendControlJobCommandAsync(
        uint dataId,
        string jobId,
        E94ControlJobCommand command,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
        => SendControlJobCommandAsync(dataId, jobId, command.ToString(), parameters, ct);

    public Task<Gem300HostJobAckResult> SendControlJobCommandAsync(
        uint dataId,
        string jobId,
        string command,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        SecsItem body = SecsItem.L(
            SecsItem.U4(dataId),
            SecsItem.A(jobId),
            SecsItem.A(command),
            Gem300HostCodec.EncodePairs(parameters));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 16,
            function: 27,
            body,
            Gem300HostReplyDecoder.DecodeJobAck,
            ct);
    }

    public Task<Gem300HostCreateObjectResult> CreateControlJobAsync(
        E94ControlJobCreateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var ctrlSpec = new SecsItem[request.ProcessJobIds.Count];
        for (int i = 0; i < request.ProcessJobIds.Count; i++)
        {
            ctrlSpec[i] = SecsItem.L(SecsItem.A(request.ProcessJobIds[i]), SecsItem.L(), SecsItem.L());
        }

        var attrs = new Dictionary<string, SecsItem>(StringComparer.Ordinal)
        {
            ["ObjID"] = SecsItem.A(request.ControlJobId),
            ["CarrierInputSpec"] = Gem300HostCodec.EncodeStringList(request.CarrierInputSpec),
            ["ProcessingCtrlSpec"] = SecsItem.L(ctrlSpec),
            ["StartMethod"] = SecsItem.Bool(request.StartMethod == E94StartMethod.AutoStart),
            ["DataCollectionPlan"] = SecsItem.A(request.DataCollectionPlan)
        };

        if (request.MaterialOutSpec is { Count: > 0 })
        {
            attrs["MtlOutSpec"] = Gem300HostCodec.EncodeStringList(request.MaterialOutSpec);
        }

        if (request.PauseEvents is { Count: > 0 })
        {
            attrs["PauseEvent"] = Gem300HostCodec.EncodeStringList(request.PauseEvents);
        }

        return _e39.CreateObjectAsync(
            $"ControlJob:{request.ControlJobId}",
            "ControlJob",
            attrs,
            ct);
    }
}
