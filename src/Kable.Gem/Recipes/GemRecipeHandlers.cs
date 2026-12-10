namespace Kable.Gem.Recipes;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Hsms.Secs2;

public sealed partial class GemRecipeManager
{
    private const byte PpgntOk = 0;
    private const byte PpgntAlreadyHave = 1;
    private const byte PpgntNoSpace = 2;
    private const byte PpgntInvalidPpid = 3;

    private const byte Ackc7Accepted = 0;
    private const byte Ackc7PermissionDenied = 1;
    private const byte Ackc7LengthError = 2;
    private const byte Ackc7NotFound = 4;

    public async Task<SecsItem> HandleS7F1Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SecsItem list = RequireList(body, 2, "S7F1");
        string ppid = ReadString(list[0], "S7F1 PPID");
        long length = ReadNonNegativeLength(list[1], "S7F1 LENGTH");

        if (string.IsNullOrWhiteSpace(ppid))
        {
            return SecsItem.B(PpgntInvalidPpid);
        }

        if (MaxRecipeSizeBytes.HasValue && length > MaxRecipeSizeBytes.Value)
        {
            return SecsItem.B(PpgntNoSpace);
        }

        if (!AllowOverwrite)
        {
            try
            {
                if (await _store.ExistsAsync(ppid, ct).ConfigureAwait(false))
                {
                    return SecsItem.B(PpgntAlreadyHave);
                }
            }
            catch (ArgumentException)
            {
                return SecsItem.B(PpgntInvalidPpid);
            }
        }

        return SecsItem.B(PpgntOk);
    }

    public async Task<SecsItem> HandleS7F3Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SecsItem list = RequireList(body, 2, "S7F3");
        string ppid = ReadString(list[0], "S7F3 PPID");
        ReadOnlyMemory<byte> ppBody = ReadBodyMemory(list[1], "S7F3 PPBODY");

        if (MaxRecipeSizeBytes.HasValue && ppBody.Length > MaxRecipeSizeBytes.Value)
        {
            return SecsItem.B(Ackc7LengthError);
        }

        return await SaveCheckedAsync(new GemRecipe(ppid, ppBody, IsFormatted: false), ct).ConfigureAwait(false);
    }

    public async Task<SecsItem> HandleS7F5Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string ppid = ReadString(RequireItem(body, "S7F5"), "S7F5 PPID");
        if (string.IsNullOrWhiteSpace(ppid))
        {
            return SecsItem.L();
        }

        GemRecipe? recipe;
        try
        {
            recipe = await _store.LoadAsync(ppid, ct).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return SecsItem.L();
        }

        return recipe is null
            ? SecsItem.L()
            : SecsItem.L(SecsItem.A(recipe.Ppid), SecsItem.B(recipe.Body));
    }

    public async Task<SecsItem> HandleS7F17Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SecsItem list = RequireList(body, 0, "S7F17");

        if (list.Count == 0)
        {
            IReadOnlyList<string> allPpids = await _store.ListPpidsAsync(ct).ConfigureAwait(false);
            foreach (string ppid in allPpids)
            {
                await _store.DeleteAsync(ppid, ct).ConfigureAwait(false);
            }

            return SecsItem.B(Ackc7Accepted);
        }

        bool allDeleted = true;
        for (int i = 0; i < list.Count; i++)
        {
            string ppid = ReadString(list[i], "S7F17 PPID");
            if (string.IsNullOrWhiteSpace(ppid))
            {
                allDeleted = false;
                continue;
            }

            try
            {
                if (!await _store.DeleteAsync(ppid, ct).ConfigureAwait(false))
                {
                    allDeleted = false;
                }
            }
            catch (ArgumentException)
            {
                allDeleted = false;
            }
        }

        return SecsItem.B(allDeleted ? Ackc7Accepted : Ackc7NotFound);
    }

    public async Task<SecsItem> HandleS7F19Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (body is not null && (body.Format != SecsItemFormat.List || body.Count != 0))
        {
            throw new FormatException("S7F19 must have an empty body.");
        }

        IReadOnlyList<string> ppids = await _store.ListPpidsAsync(ct).ConfigureAwait(false);
        return SecsItem.List(ppids.Select(static ppid => SecsItem.A(ppid)));
    }

    public async Task<SecsItem> HandleS7F23Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        SecsItem list = RequireList(body, 4, "S7F23");
        string ppid = ReadString(list[0], "S7F23 PPID");
        _ = ReadString(list[1], "S7F23 MDLN");
        _ = ReadString(list[2], "S7F23 SOFTREV");

        SecsItem commandsList = RequireList(list[3], 0, "S7F23 commands");
        var commands = new GemCcodeCommand[commandsList.Count];
        for (int i = 0; i < commands.Length; i++)
        {
            SecsItem entry = RequireList(commandsList[i], 2, "S7F23 command entry");
            string ccode = ReadCcode(entry[0]);
            SecsItem parameters = RequireList(entry[1], 0, "S7F23 parameters");
            commands[i] = new GemCcodeCommand(ccode, parameters.Items);
        }

        byte[] encoded = Secs2Encoder.Encode(list);
        if (MaxRecipeSizeBytes.HasValue && encoded.Length > MaxRecipeSizeBytes.Value)
        {
            return SecsItem.B(Ackc7LengthError);
        }

        var recipe = new GemRecipe(ppid, encoded, IsFormatted: true, CcodeCommands: commands);
        return await SaveCheckedAsync(recipe, ct).ConfigureAwait(false);
    }

    public async Task<SecsItem> HandleS7F25Async(SecsItem? body, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string ppid = ReadString(RequireItem(body, "S7F25"), "S7F25 PPID");
        if (string.IsNullOrWhiteSpace(ppid))
        {
            return SecsItem.L();
        }

        GemRecipe? recipe;
        try
        {
            recipe = await _store.LoadAsync(ppid, ct).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            return SecsItem.L();
        }

        if (recipe is null || !recipe.IsFormatted)
        {
            return SecsItem.L();
        }

        IReadOnlyList<GemCcodeCommand> commands = recipe.CcodeCommands ?? Array.Empty<GemCcodeCommand>();
        SecsItem commandItems = SecsItem.List(commands.Select(static cmd =>
            SecsItem.L(SecsItem.A(cmd.Code), SecsItem.List(cmd.Parameters))));

        return SecsItem.L(
            SecsItem.A(recipe.Ppid),
            SecsItem.A(_options.ModelName),
            SecsItem.A(_options.SoftwareRevision),
            commandItems);
    }

    private async Task<SecsItem> SaveCheckedAsync(GemRecipe recipe, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(recipe.Ppid))
        {
            return SecsItem.B(Ackc7PermissionDenied);
        }

        try
        {
            if (!AllowOverwrite && await _store.ExistsAsync(recipe.Ppid, ct).ConfigureAwait(false))
            {
                return SecsItem.B(Ackc7PermissionDenied);
            }

            await _store.SaveAsync(recipe, ct).ConfigureAwait(false);
            return SecsItem.B(Ackc7Accepted);
        }
        catch (ArgumentException)
        {
            return SecsItem.B(Ackc7PermissionDenied);
        }
    }

    private static SecsItem RequireItem(SecsItem? body, string context)
        => body ?? throw new FormatException($"{context} requires a SECS-II body.");

    private static SecsItem RequireList(SecsItem? item, int minCount, string context)
    {
        if (item is null || item.Format != SecsItemFormat.List || item.Count < minCount)
        {
            throw new FormatException($"{context} requires a SECS-II List with at least {minCount} item(s).");
        }

        return item;
    }

    private static string ReadString(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException($"{context} must be ASCII or JIS-8.");
        }

        return item.GetString();
    }

    private static string ReadCcode(SecsItem item) => item.Format switch
    {
        SecsItemFormat.Ascii or SecsItemFormat.Jis8 => item.GetString(),
        SecsItemFormat.U1 => item.GetU1().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.U2 => item.GetU2().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.U4 => item.GetU4().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.I1 => item.GetI1().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.I2 => item.GetI2().ToString(CultureInfo.InvariantCulture),
        SecsItemFormat.I4 => item.GetI4().ToString(CultureInfo.InvariantCulture),
        _ => throw new FormatException($"Unsupported CCODE format {item.Format}.")
    };

    private static ReadOnlyMemory<byte> ReadBodyMemory(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Binary or SecsItemFormat.U1 or SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException($"{context} must be Binary, U1, ASCII, or JIS-8.");
        }

        return item.GetMemory();
    }

    private static long ReadNonNegativeLength(SecsItem item, string context)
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
            _ => throw new FormatException($"{context} must be an integer SECS-II item.")
        };

        if (value < 0)
        {
            throw new FormatException($"{context} cannot be negative.");
        }

        return value;
    }
}
