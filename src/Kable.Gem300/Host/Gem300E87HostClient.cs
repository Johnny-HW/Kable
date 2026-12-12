namespace Kable.Gem300.Host;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Host;
using Kable.Gem300.E87;
using Kable.Hsms.Secs2;

/// <summary>
/// Typed Host-side SEMI E87 CMS client helpers for S3F17/S3F18 and S3F25/S3F26.
/// </summary>
public sealed class Gem300E87HostClient
{
    private readonly GemHostSimulator _gem;

    internal Gem300E87HostClient(GemHostSimulator gem)
    {
        _gem = gem ?? throw new ArgumentNullException(nameof(gem));
    }

    public Task<E87ActionResult> SendCarrierActionAsync(
        uint dataId,
        string action,
        string carrierId,
        byte portId,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(carrierId);

        SecsItem body = SecsItem.L(
            SecsItem.U4(dataId),
            SecsItem.A(action),
            SecsItem.A(carrierId),
            SecsItem.U1(portId),
            Gem300HostCodec.EncodePairs(parameters));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 3,
            function: 17,
            body,
            Gem300HostReplyDecoder.DecodeE87Ack,
            ct);
    }

    public Task<E87ActionResult> BindCarrierAsync(
        uint dataId,
        string carrierId,
        byte portId,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
        => SendCarrierActionAsync(dataId, "Bind", carrierId, portId, parameters, ct);

    public Task<E87ActionResult> CancelBindAsync(
        uint dataId,
        string carrierId,
        byte portId,
        CancellationToken ct = default)
        => SendCarrierActionAsync(dataId, "CancelBind", carrierId, portId, parameters: null, ct);

    public Task<E87ActionResult> ProceedWithCarrierAsync(
        uint dataId,
        string carrierId,
        byte portId,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
        => SendCarrierActionAsync(dataId, "ProceedWithCarrier", carrierId, portId, parameters, ct);

    public Task<E87ActionResult> CancelCarrierAsync(
        uint dataId,
        string carrierId,
        byte portId,
        CancellationToken ct = default)
        => SendCarrierActionAsync(dataId, "CancelCarrier", carrierId, portId, parameters: null, ct);

    public Task<E87ActionResult> CarrierReleaseAsync(
        uint dataId,
        string carrierId,
        byte portId,
        CancellationToken ct = default)
        => SendCarrierActionAsync(dataId, "CarrierRelease", carrierId, portId, parameters: null, ct);

    public Task<E87ActionResult> SendPortActionAsync(
        string action,
        byte portId,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        SecsItem body = SecsItem.L(
            SecsItem.A(action),
            SecsItem.U1(portId),
            Gem300HostCodec.EncodePairs(parameters));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 3,
            function: 25,
            body,
            Gem300HostReplyDecoder.DecodeE87Ack,
            ct);
    }

    public Task<E87ChangeAccessResult> ChangeAccessS3F27Async(
        E87AccessMode accessMode,
        IReadOnlyList<byte>? portIds = null,
        CancellationToken ct = default)
    {
        SecsItem body = SecsItem.L(
            SecsItem.U1((byte)accessMode),
            Gem300HostCodec.EncodeByteList(portIds));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 3,
            function: 27,
            body,
            E87SecsCodec.DecodeS3F28,
            ct);
    }
}
