namespace Kable.Gem.Host;

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Abstractions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

public sealed partial class GemHostSimulator
{
    private readonly ConcurrentDictionary<string, GemRecipe> _hostRecipes = new(StringComparer.Ordinal);
    private int _hostRecipeGrant;

    /// <summary>
    /// Configurable PPGNT acknowledge code returned to equipment S7F1 Load Inquire requests (default <c>0</c> = OK).
    /// </summary>
    public byte HostRecipeGrant
    {
        get => (byte)Volatile.Read(ref _hostRecipeGrant);
        set => Volatile.Write(ref _hostRecipeGrant, value);
    }

    /// <summary>
    /// Registers a recipe in the host-side store for equipment S7F5 download requests.
    /// </summary>
    public void RegisterHostRecipe(string ppid, ReadOnlyMemory<byte> body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ppid);
        RegisterHostRecipe(new GemRecipe(ppid, body.ToArray(), IsFormatted: false));
    }

    /// <summary>
    /// Registers a <see cref="GemRecipe"/> in the host-side store for equipment S7F5 download requests.
    /// </summary>
    public void RegisterHostRecipe(GemRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (string.IsNullOrWhiteSpace(recipe.Ppid))
        {
            throw new ArgumentException("Recipe PPID cannot be null or whitespace.", nameof(recipe));
        }

        _hostRecipes[recipe.Ppid] = new GemRecipe(
            recipe.Ppid,
            recipe.Body.ToArray(),
            recipe.IsFormatted,
            recipe.CcodeCommands);
    }

    /// <summary>
    /// Attempts to retrieve a recipe uploaded by equipment via S7F3 or registered on the host.
    /// </summary>
    public bool TryGetUploadedRecipe(string ppid, [NotNullWhen(true)] out GemRecipe? recipe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ppid);
        return _hostRecipes.TryGetValue(ppid, out recipe);
    }

    /// <summary>
    /// Requests formatted status data from equipment via SEMI E30 S1F5/S1F6.
    /// </summary>
    public async Task<SecsItem> RequestFormattedStatusS1F5Async(byte sfcd, CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(1, 5, SecsItem.B(sfcd), ct).ConfigureAwait(false);
        return RequireBody(reply, "S1F6");
    }

    /// <summary>
    /// Sends a legacy ASCII remote command via SEMI E5 S2F21/S2F22 and returns CMDA.
    /// </summary>
    public Task<byte> SendLegacyRemoteCommandS2F21Async(string command, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        return SendLegacyRemoteCommandCoreAsync(SecsItem.A(command), ct);
    }

    /// <summary>
    /// Sends a legacy binary-coded remote command via SEMI E5 S2F21/S2F22 and returns CMDA.
    /// </summary>
    public Task<byte> SendLegacyRemoteCommandS2F21Async(byte commandCode, CancellationToken ct = default)
        => SendLegacyRemoteCommandCoreAsync(SecsItem.B(commandCode), ct);

    internal SecsItem HandleEquipmentS7F1(HsmsMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var list = RequireList(message.DecodeBody(), 2, "S7F1");
        string ppid = ReadRecipeString(list[0], "S7F1 PPID");
        _ = ReadRecipeLength(list[1], "S7F1 LENGTH");

        byte grant = HostRecipeGrant;
        if (grant != 0)
        {
            return SecsItem.B(grant);
        }

        return string.IsNullOrWhiteSpace(ppid)
            ? SecsItem.B(0x03)
            : SecsItem.B(0x00);
    }

    internal SecsItem HandleEquipmentS7F3(HsmsMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var list = RequireList(message.DecodeBody(), 2, "S7F3");
        string ppid = ReadRecipeString(list[0], "S7F3 PPID");
        ReadOnlyMemory<byte> ppBody = ReadRecipeBody(list[1], "S7F3 PPBODY");

        if (string.IsNullOrWhiteSpace(ppid))
        {
            return SecsItem.B(0x01);
        }

        _hostRecipes[ppid] = new GemRecipe(ppid, ppBody.ToArray(), IsFormatted: false);
        return SecsItem.B(0x00);
    }

    internal SecsItem HandleEquipmentS7F5(HsmsMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        string ppid = ReadRecipeString(RequireBody(message, "S7F5"), "S7F5 PPID");
        if (string.IsNullOrWhiteSpace(ppid) || !_hostRecipes.TryGetValue(ppid, out GemRecipe? recipe))
        {
            return SecsItem.L();
        }

        return SecsItem.L(SecsItem.A(recipe.Ppid), SecsItem.B(recipe.Body));
    }

    private async Task<byte> SendLegacyRemoteCommandCoreAsync(SecsItem rcmd, CancellationToken ct)
    {
        var reply = await SendRequiredAsync(2, 21, rcmd, ct).ConfigureAwait(false);
        return ReadByte(RequireBody(reply, "S2F22"));
    }

    private static string ReadRecipeString(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new ProtocolViolationException($"{context} must be ASCII or JIS-8.");
        }

        return item.GetString();
    }

    private static ReadOnlyMemory<byte> ReadRecipeBody(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Binary or SecsItemFormat.U1 or SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new ProtocolViolationException($"{context} must be Binary, U1, ASCII, or JIS-8.");
        }

        return item.GetMemory();
    }

    private static long ReadRecipeLength(SecsItem item, string context)
    {
        long value = item.Format switch
        {
            SecsItemFormat.U1 => item.GetU1(),
            SecsItemFormat.U2 => item.GetU2(),
            SecsItemFormat.U4 => item.GetU4(),
            SecsItemFormat.U8 => checked((long)item.GetU8()),
            SecsItemFormat.I1 => item.GetI1(),
            SecsItemFormat.I2 => item.GetI2(),
            SecsItemFormat.I4 => item.GetI4(),
            SecsItemFormat.I8 => item.GetI8(),
            _ => throw new ProtocolViolationException($"{context} must be an integer SECS-II item.")
        };

        if (value < 0)
        {
            throw new ProtocolViolationException($"{context} cannot be negative.");
        }

        return value;
    }
}
