namespace Kable.Gem.Recipes;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Abstractions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

/// <summary>
/// Result of an equipment-initiated recipe upload to the host (S7F1/S7F2 and S7F3/S7F4).
/// </summary>
public sealed record GemRecipeTransferResult(
    bool Accepted,
    byte? GrantCode,
    byte? AckCode);

/// <summary>
/// Result of an equipment-initiated recipe download from the host (S7F5/S7F6).
/// </summary>
public sealed record GemRecipeDownloadResult(
    bool Found,
    bool Saved,
    GemRecipe? Recipe,
    byte? AckCode = null);

/// <summary>
/// Initiates equipment-driven SEMI E30 Stream 7 recipe transfers with a host over <see cref="IGemTransport"/>.
/// </summary>
public sealed class GemRecipeInitiator
{
    private const byte PpgntOk = 0;
    private const byte Ackc7Accepted = 0;
    private const byte Ackc7PermissionDenied = 1;
    private const byte Ackc7LengthError = 2;

    private readonly IGemRecipeStore _store;
    private readonly long? _maxRecipeSizeBytes;
    private readonly bool _allowOverwrite;

    public GemRecipeInitiator(
        IGemRecipeStore store,
        long? maxRecipeSizeBytes = null,
        bool allowOverwrite = true)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (maxRecipeSizeBytes is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRecipeSizeBytes), "Max recipe size must be positive when specified.");
        }

        _store = store;
        _maxRecipeSizeBytes = maxRecipeSizeBytes;
        _allowOverwrite = allowOverwrite;
    }

    /// <summary>
    /// Uploads a locally stored recipe to the host via optional S7F1/S7F2 Load Inquire followed by S7F3/S7F4 Send.
    /// </summary>
    public async Task<GemRecipeTransferResult> UploadRecipeToHostAsync(
        IGemTransport transport,
        string ppid,
        bool sendInquire = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentException.ThrowIfNullOrWhiteSpace(ppid);
        ct.ThrowIfCancellationRequested();

        GemRecipe recipe = await _store.LoadAsync(ppid, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Recipe '{ppid}' was not found in the local recipe store.");

        byte? grantCode = null;
        if (sendInquire)
        {
            SecsItem s7f1Body = SecsItem.L(SecsItem.A(recipe.Ppid), SecsItem.U4((uint)recipe.Body.Length));
            HsmsMessage s7f2 = await SendRequiredAsync(transport, 7, 1, s7f1Body, ct).ConfigureAwait(false);
            byte ppgnt = ReadByte(DecodeRequiredBody(s7f2, "S7F2"), "S7F2 PPGNT");
            grantCode = ppgnt;
            if (ppgnt != PpgntOk)
            {
                return new GemRecipeTransferResult(Accepted: false, GrantCode: grantCode, AckCode: null);
            }
        }

        SecsItem s7f3Body = SecsItem.L(SecsItem.A(recipe.Ppid), SecsItem.B(recipe.Body));
        HsmsMessage s7f4 = await SendRequiredAsync(transport, 7, 3, s7f3Body, ct).ConfigureAwait(false);
        byte ackc7 = ReadByte(DecodeRequiredBody(s7f4, "S7F4"), "S7F4 ACKC7");

        return new GemRecipeTransferResult(
            Accepted: ackc7 == Ackc7Accepted,
            GrantCode: grantCode,
            AckCode: ackc7);
    }

    /// <summary>
    /// Requests a recipe from the host via S7F5/S7F6 and optionally validates and persists it into <see cref="IGemRecipeStore"/>.
    /// </summary>
    public async Task<GemRecipeDownloadResult> DownloadRecipeFromHostAsync(
        IGemTransport transport,
        string ppid,
        bool saveToStore = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentException.ThrowIfNullOrWhiteSpace(ppid);
        ct.ThrowIfCancellationRequested();

        HsmsMessage s7f6 = await SendRequiredAsync(transport, 7, 5, SecsItem.A(ppid), ct).ConfigureAwait(false);
        SecsItem root = GemRecipeManager.RequireList(DecodeBody(s7f6, "S7F6"), 0, "S7F6");
        if (root.Count == 0)
        {
            return new GemRecipeDownloadResult(Found: false, Saved: false, Recipe: null);
        }

        if (root.Count != 2)
        {
            throw new FormatException("S7F6 must contain 0 or 2 items.");
        }

        string receivedPpid = GemRecipeManager.ReadString(root[0], "S7F6 PPID");
        ReadOnlyMemory<byte> receivedBody = GemRecipeManager.ReadBodyMemory(root[1], "S7F6 PPBODY");
        var recipe = new GemRecipe(receivedPpid, receivedBody.ToArray(), IsFormatted: false);

        if (!saveToStore)
        {
            return new GemRecipeDownloadResult(Found: true, Saved: false, Recipe: recipe);
        }

        return await SaveDownloadedAsync(recipe, ct).ConfigureAwait(false);
    }

    private async Task<GemRecipeDownloadResult> SaveDownloadedAsync(GemRecipe recipe, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(recipe.Ppid))
        {
            return new GemRecipeDownloadResult(Found: true, Saved: false, Recipe: recipe, AckCode: Ackc7PermissionDenied);
        }

        if (_maxRecipeSizeBytes.HasValue && recipe.Body.Length > _maxRecipeSizeBytes.Value)
        {
            return new GemRecipeDownloadResult(Found: true, Saved: false, Recipe: recipe, AckCode: Ackc7LengthError);
        }

        try
        {
            if (!_allowOverwrite && await _store.ExistsAsync(recipe.Ppid, ct).ConfigureAwait(false))
            {
                return new GemRecipeDownloadResult(Found: true, Saved: false, Recipe: recipe, AckCode: Ackc7PermissionDenied);
            }

            await _store.SaveAsync(recipe, ct).ConfigureAwait(false);
            return new GemRecipeDownloadResult(Found: true, Saved: true, Recipe: recipe, AckCode: Ackc7Accepted);
        }
        catch (ArgumentException)
        {
            return new GemRecipeDownloadResult(Found: true, Saved: false, Recipe: recipe, AckCode: Ackc7PermissionDenied);
        }
    }

    private static async Task<HsmsMessage> SendRequiredAsync(
        IGemTransport transport,
        byte stream,
        byte function,
        SecsItem body,
        CancellationToken ct)
    {
        HsmsMessage? reply = await transport
            .SendPrimaryAsync(stream, function, body, replyExpected: true, ct)
            .ConfigureAwait(false);
        return reply ?? throw new ProtocolViolationException($"Expected secondary reply for S{stream}F{function} but received null.");
    }

    private static SecsItem? DecodeBody(HsmsMessage message, string context)
    {
        try
        {
            return message.DecodeBody();
        }
        catch (ProtocolViolationException ex)
        {
            throw new FormatException($"Malformed SECS-II body in {context} message.", ex);
        }
    }

    private static SecsItem DecodeRequiredBody(HsmsMessage message, string context)
        => DecodeBody(message, context) ?? throw new FormatException($"{context} reply is missing a SECS-II body.");

    private static byte ReadByte(SecsItem item, string context) => item.Format switch
    {
        SecsItemFormat.Binary when item.GetBytes().Length >= 1 => item.GetBytes()[0],
        SecsItemFormat.U1 => item.GetU1(),
        SecsItemFormat.I1 => checked((byte)item.GetI1()),
        SecsItemFormat.U2 => checked((byte)item.GetU2()),
        SecsItemFormat.U4 => checked((byte)item.GetU4()),
        _ => throw new FormatException($"{context} must be a byte-compatible SECS-II item.")
    };
}
