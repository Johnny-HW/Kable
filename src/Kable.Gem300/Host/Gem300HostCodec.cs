namespace Kable.Gem300.Host;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Host;
using Kable.Gem300.E39;
using Kable.Gem300.E40;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Shared SECS-II send pipeline and request builders for <see cref="Gem300HostSimulator"/>.
/// </summary>
internal static class Gem300HostCodec
{
    public static async Task<T> SendAndDecodeAsync<T>(
        GemHostSimulator gem,
        byte stream,
        byte function,
        SecsItem? body,
        Func<SecsItem?, string, T> decoder,
        CancellationToken ct)
    {
        HsmsMessage? reply = await gem.SendRawAsync(stream, function, body, replyExpected: true, ct).ConfigureAwait(false);
        if (reply is null)
        {
            throw new ProtocolViolationException($"Expected secondary reply for S{stream}F{function} but received null.");
        }

        string replyContext = $"S{stream}F{function + 1}";
        return decoder(reply.DecodeBody(), replyContext);
    }

    public static SecsItem EncodePairs(IReadOnlyDictionary<string, SecsItem>? pairs)
    {
        if (pairs is null || pairs.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[pairs.Count];
        int idx = 0;
        foreach (KeyValuePair<string, SecsItem> kvp in pairs)
        {
            if (string.IsNullOrEmpty(kvp.Key))
            {
                throw new ArgumentException("Attribute name cannot be null or empty.", nameof(pairs));
            }

            ArgumentNullException.ThrowIfNull(kvp.Value, nameof(pairs));
            items[idx++] = SecsItem.L(SecsItem.A(kvp.Key), kvp.Value);
        }

        return SecsItem.L(items);
    }

    public static SecsItem EncodeStringList(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            items[i] = SecsItem.A(values[i]);
        }

        return SecsItem.L(items);
    }

    public static SecsItem EncodeByteList(IReadOnlyList<byte>? values)
    {
        if (values is null || values.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            items[i] = SecsItem.U1(values[i]);
        }

        return SecsItem.L(items);
    }

    public static SecsItem EncodeFilters(IReadOnlyList<E39AttributeFilter>? filters)
    {
        if (filters is null || filters.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[filters.Count];
        for (int i = 0; i < filters.Count; i++)
        {
            E39AttributeFilter f = filters[i];
            items[i] = SecsItem.L(SecsItem.A(f.AttributeName), f.Value, SecsItem.U1((byte)f.Relation));
        }

        return SecsItem.L(items);
    }

    public static SecsItem EncodeProcessJobDefinition(E40ProcessJobCreateRequest request, bool includeDataId)
    {
        SecsItem pauseItems = EncodeStringList(request.PauseEvents);
        SecsItem recipeParams = EncodePairs(request.Recipe.Parameters);
        SecsItem recipeItem = SecsItem.L(
            SecsItem.U1((byte)request.Recipe.Method),
            SecsItem.A(request.Recipe.RecipeId),
            recipeParams);

        SecsItem[] body = includeDataId
            ? [
                SecsItem.U4(request.DataId),
                SecsItem.A(request.ProcessJobId),
                SecsItem.B((byte)request.MaterialFormat),
                E40SecsCodec.EncodeMaterialList(request.Materials),
                recipeItem,
                SecsItem.Bool(request.ProcessStart),
                pauseItems
            ]
            : [
                SecsItem.A(request.ProcessJobId),
                SecsItem.B((byte)request.MaterialFormat),
                E40SecsCodec.EncodeMaterialList(request.Materials),
                recipeItem,
                SecsItem.Bool(request.ProcessStart),
                pauseItems
            ];

        return SecsItem.L(body);
    }
}
