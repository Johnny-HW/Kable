namespace Kable.Gem.Recipes;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Atomic file-system <see cref="IGemRecipeStore"/> with strict path-traversal protection on PPIDs.
/// </summary>
public sealed class FileSystemGemRecipeStore : IGemRecipeStore
{
    private const string FileExtension = ".krecipe";

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] ForbiddenChars = ['/', '\\', ':', '\0'];

    private readonly string _rootDirectory;
    private readonly string _rootWithSeparator;

    public FileSystemGemRecipeStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _rootDirectory = Path.GetFullPath(rootDirectory);
        _rootWithSeparator = _rootDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? _rootDirectory
            : _rootDirectory + Path.DirectorySeparatorChar;
    }

    public async Task SaveAsync(GemRecipe recipe, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(recipe);

        string targetPath = ResolveSafePath(recipe.Ppid);
        Directory.CreateDirectory(_rootDirectory);

        byte[] payload = Secs2Encoder.Encode(BuildEnvelope(recipe));
        string tempPath = Path.Combine(_rootDirectory, $".{Guid.NewGuid():N}.tmp");

        try
        {
            var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true);
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(payload, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public async Task<GemRecipe?> LoadAsync(string ppid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string targetPath = ResolveSafePath(ppid);

        if (!File.Exists(targetPath))
        {
            return null;
        }

        try
        {
            var stream = new FileStream(
                targetPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                bufferSize: 4096,
                useAsync: true);
            await using (stream.ConfigureAwait(false))
            {
                int length = checked((int)stream.Length);
                byte[] buffer = new byte[length];
                await stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
                return DecodeEnvelope(Secs2Decoder.Decode(buffer));
            }
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public Task<bool> DeleteAsync(string ppid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string targetPath = ResolveSafePath(ppid);

        if (!File.Exists(targetPath))
        {
            return Task.FromResult(false);
        }

        File.Delete(targetPath);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<string>> ListPpidsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!Directory.Exists(_rootDirectory))
        {
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }

        string[] ppids = Directory.EnumerateFiles(_rootDirectory, $"*{FileExtension}", SearchOption.TopDirectoryOnly)
            .Select(static path => Path.GetFileNameWithoutExtension(path))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        return Task.FromResult<IReadOnlyList<string>>(ppids);
    }

    public Task<bool> ExistsAsync(string ppid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string targetPath = ResolveSafePath(ppid);
        return Task.FromResult(File.Exists(targetPath));
    }

    private string ResolveSafePath(string ppid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ppid);

        if (ppid is "." or ".."
            || ppid.Contains("..", StringComparison.Ordinal)
            || Path.IsPathRooted(ppid)
            || ppid.IndexOfAny(ForbiddenChars) >= 0
            || ppid.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"Invalid PPID '{ppid}': potential path traversal or illegal filename character.", nameof(ppid));
        }

        for (int i = 0; i < ppid.Length; i++)
        {
            if (char.IsControl(ppid[i]))
            {
                throw new ArgumentException($"Invalid PPID '{ppid}': control characters are not permitted.", nameof(ppid));
            }
        }

        if (ReservedWindowsNames.Contains(ppid))
        {
            throw new ArgumentException($"Invalid PPID '{ppid}': reserved device name is not permitted.", nameof(ppid));
        }

        string fileName = ppid + FileExtension;
        string fullPath = Path.GetFullPath(Path.Combine(_rootDirectory, fileName));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullPath.StartsWith(_rootWithSeparator, comparison)
            || !string.Equals(Path.GetFileName(fullPath), fileName, comparison))
        {
            throw new ArgumentException($"Invalid PPID '{ppid}': resolved path escapes recipe root directory.", nameof(ppid));
        }

        return fullPath;
    }

    private static SecsItem BuildEnvelope(GemRecipe recipe)
    {
        SecsItem commandsItem = recipe.CcodeCommands is null
            ? SecsItem.U1(0)
            : SecsItem.List(recipe.CcodeCommands.Select(static cmd =>
                SecsItem.L(SecsItem.A(cmd.Code), SecsItem.List(cmd.Parameters))));

        return SecsItem.L(
            SecsItem.A(recipe.Ppid),
            SecsItem.B(recipe.Body),
            SecsItem.Bool(recipe.IsFormatted),
            commandsItem);
    }

    private static GemRecipe DecodeEnvelope(SecsItem root)
    {
        if (root.Format != SecsItemFormat.List || root.Count < 4)
        {
            throw new InvalidDataException("Stored recipe file has an invalid envelope.");
        }

        string ppid = root[0].GetString();
        ReadOnlyMemory<byte> body = root[1].GetMemory();
        bool isFormatted = root[2].GetBoolean();

        IReadOnlyList<GemCcodeCommand>? commands = null;
        if (root[3].Format == SecsItemFormat.List)
        {
            var list = new GemCcodeCommand[root[3].Count];
            for (int i = 0; i < list.Length; i++)
            {
                SecsItem entry = root[3][i];
                if (entry.Format != SecsItemFormat.List || entry.Count < 2 || entry[1].Format != SecsItemFormat.List)
                {
                    throw new InvalidDataException("Stored recipe file has an invalid CCODE command entry.");
                }

                list[i] = new GemCcodeCommand(entry[0].GetString(), entry[1].Items);
            }

            commands = list;
        }

        return new GemRecipe(ppid, body, isFormatted, commands);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
