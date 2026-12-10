namespace Kable.Gem300.Host;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Host;
using Kable.Gem300.E39;
using Kable.Hsms.Secs2;

/// <summary>
/// Typed Host-side SEMI E39 OSS client helpers for S14F1..S14F14.
/// </summary>
public sealed class Gem300E39HostClient
{
    private readonly GemHostSimulator _gem;

    internal Gem300E39HostClient(GemHostSimulator gem)
    {
        _gem = gem ?? throw new ArgumentNullException(nameof(gem));
    }

    public Task<Gem300HostAttributeQueryResult> GetAttributesAsync(
        string objectSpecifier = "",
        string objectType = "",
        IReadOnlyList<string>? objectIds = null,
        IReadOnlyList<E39AttributeFilter>? filters = null,
        IReadOnlyList<string>? attributeNames = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(objectSpecifier);
        ArgumentNullException.ThrowIfNull(objectType);

        SecsItem body = SecsItem.L(
            SecsItem.A(objectSpecifier),
            SecsItem.A(objectType),
            Gem300HostCodec.EncodeStringList(objectIds),
            Gem300HostCodec.EncodeFilters(filters),
            Gem300HostCodec.EncodeStringList(attributeNames));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 14,
            function: 1,
            body,
            Gem300HostReplyDecoder.DecodeAttributeQueryReply,
            ct);
    }

    public Task<Gem300HostAttributeQueryResult> SetAttributesAsync(
        string objectSpecifier,
        string objectType,
        IReadOnlyList<string>? objectIds,
        IReadOnlyDictionary<string, SecsItem> updates,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(objectSpecifier);
        ArgumentNullException.ThrowIfNull(objectType);
        ArgumentNullException.ThrowIfNull(updates);

        SecsItem body = SecsItem.L(
            SecsItem.A(objectSpecifier),
            SecsItem.A(objectType),
            Gem300HostCodec.EncodeStringList(objectIds),
            Gem300HostCodec.EncodePairs(updates));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 14,
            function: 3,
            body,
            Gem300HostReplyDecoder.DecodeAttributeQueryReply,
            ct);
    }

    public Task<Gem300HostObjectTypesResult> GetObjectTypesAsync(
        string objectSpecifier = "",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(objectSpecifier);
        SecsItem body = string.IsNullOrEmpty(objectSpecifier)
            ? SecsItem.L()
            : SecsItem.A(objectSpecifier);

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 14,
            function: 5,
            body,
            Gem300HostReplyDecoder.DecodeObjectTypesReply,
            ct);
    }

    public Task<Gem300HostAttributeNamesResult> GetAttributeNamesAsync(
        string objectSpecifier = "",
        IReadOnlyList<string>? objectTypes = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(objectSpecifier);
        SecsItem body = SecsItem.L(
            SecsItem.A(objectSpecifier),
            Gem300HostCodec.EncodeStringList(objectTypes));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 14,
            function: 7,
            body,
            Gem300HostReplyDecoder.DecodeAttributeNamesReply,
            ct);
    }

    public Task<Gem300HostCreateObjectResult> CreateObjectAsync(
        string objectSpecifier,
        string objectType,
        IReadOnlyDictionary<string, SecsItem>? attributes = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(objectSpecifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectType);

        SecsItem body = SecsItem.L(
            SecsItem.A(objectSpecifier),
            SecsItem.A(objectType),
            Gem300HostCodec.EncodePairs(attributes));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 14,
            function: 9,
            body,
            Gem300HostReplyDecoder.DecodeCreateObjectReply,
            ct);
    }

    public Task<Gem300HostActionResult> DeleteObjectAsync(
        string objectSpecifier,
        IReadOnlyDictionary<string, SecsItem>? attributes = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(objectSpecifier);

        SecsItem body = SecsItem.L(
            SecsItem.A(objectSpecifier),
            Gem300HostCodec.EncodePairs(attributes));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 14,
            function: 11,
            body,
            Gem300HostReplyDecoder.DecodeActionOrDeleteReply,
            ct);
    }

    public Task<Gem300HostActionResult> DeleteObjectAsync(
        string objectSpecifier,
        string objectType,
        IReadOnlyList<string> objectIds,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(objectSpecifier);
        ArgumentNullException.ThrowIfNull(objectType);
        ArgumentNullException.ThrowIfNull(objectIds);

        SecsItem body = SecsItem.L(
            SecsItem.A(objectSpecifier),
            SecsItem.A(objectType),
            Gem300HostCodec.EncodeStringList(objectIds));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 14,
            function: 11,
            body,
            Gem300HostReplyDecoder.DecodeActionOrDeleteReply,
            ct);
    }

    public Task<Gem300HostActionResult> ExecuteActionAsync(
        string objectSpecifier,
        string command,
        IReadOnlyDictionary<string, SecsItem>? parameters = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectSpecifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        SecsItem body = SecsItem.L(
            SecsItem.A(objectSpecifier),
            SecsItem.A(command),
            Gem300HostCodec.EncodePairs(parameters));

        return Gem300HostCodec.SendAndDecodeAsync(
            _gem,
            stream: 14,
            function: 13,
            body,
            Gem300HostReplyDecoder.DecodeActionOrDeleteReply,
            ct);
    }
}
