namespace Kable.Gem.Recipes;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Thread-safe in-memory <see cref="IGemRecipeStore"/> for testing and volatile equipment configurations.
/// </summary>
public sealed class InMemoryGemRecipeStore : IGemRecipeStore
{
    private readonly ConcurrentDictionary<string, GemRecipe> _recipes = new(StringComparer.Ordinal);

    public Task SaveAsync(GemRecipe recipe, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(recipe);
        ValidatePpid(recipe.Ppid);

        var copy = CloneRecipe(recipe);
        _recipes[copy.Ppid] = copy;
        return Task.CompletedTask;
    }

    public Task<GemRecipe?> LoadAsync(string ppid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ValidatePpid(ppid);

        return Task.FromResult(_recipes.TryGetValue(ppid, out var recipe) ? CloneRecipe(recipe) : null);
    }

    public Task<bool> DeleteAsync(string ppid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ValidatePpid(ppid);

        return Task.FromResult(_recipes.TryRemove(ppid, out _));
    }

    public Task<IReadOnlyList<string>> ListPpidsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        string[] ppids = _recipes.Keys
            .OrderBy(static k => k, StringComparer.Ordinal)
            .ToArray();
        return Task.FromResult<IReadOnlyList<string>>(ppids);
    }

    public Task<bool> ExistsAsync(string ppid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ValidatePpid(ppid);

        return Task.FromResult(_recipes.ContainsKey(ppid));
    }

    private static void ValidatePpid(string ppid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ppid);
    }

    private static GemRecipe CloneRecipe(GemRecipe recipe)
    {
        byte[] bodyCopy = recipe.Body.IsEmpty ? Array.Empty<byte>() : recipe.Body.ToArray();
        IReadOnlyList<GemCcodeCommand>? commandsCopy = null;

        if (recipe.CcodeCommands is not null)
        {
            var cloned = new GemCcodeCommand[recipe.CcodeCommands.Count];
            for (int i = 0; i < recipe.CcodeCommands.Count; i++)
            {
                var cmd = recipe.CcodeCommands[i];
                SecsItem[] paramCopy = cmd.Parameters.Count == 0
                    ? Array.Empty<SecsItem>()
                    : cmd.Parameters.ToArray();
                cloned[i] = new GemCcodeCommand(cmd.Code, paramCopy);
            }

            commandsCopy = cloned;
        }

        return new GemRecipe(recipe.Ppid, bodyCopy, recipe.IsFormatted, commandsCopy);
    }
}
