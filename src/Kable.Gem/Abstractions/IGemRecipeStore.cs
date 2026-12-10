namespace Kable.Gem.Abstractions;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Hsms.Secs2;

/// <summary>
/// Single command entry inside a SEMI E30 formatted process program (S7F23/S7F25).
/// </summary>
public sealed record GemCcodeCommand(string Code, IReadOnlyList<SecsItem> Parameters);

/// <summary>
/// Process program payload supporting unformatted binary and formatted CCODE recipes.
/// </summary>
public sealed record GemRecipe(
    string Ppid,
    ReadOnlyMemory<byte> Body,
    bool IsFormatted = false,
    IReadOnlyList<GemCcodeCommand>? CcodeCommands = null);

/// <summary>
/// Storage contract for SEMI E30 process program management (Stream 7).
/// </summary>
public interface IGemRecipeStore
{
    Task SaveAsync(GemRecipe recipe, CancellationToken ct = default);
    Task<GemRecipe?> LoadAsync(string ppid, CancellationToken ct = default);
    Task<bool> DeleteAsync(string ppid, CancellationToken ct = default);
    Task<IReadOnlyList<string>> ListPpidsAsync(CancellationToken ct = default);
    Task<bool> ExistsAsync(string ppid, CancellationToken ct = default);
}
