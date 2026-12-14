namespace Common.Testing.IO;

/// <summary>
/// Creates an isolated temporary directory for a test and deletes it recursively on disposal.
/// </summary>
public sealed class TempDirectoryScope : IDisposable
{
    private bool _disposed;

    /// <summary>Initializes a new isolated temporary directory under the system temp path.</summary>
    public TempDirectoryScope(string? prefix = null)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string sanitizedPrefix = string.IsNullOrWhiteSpace(prefix)
            ? "common-test"
            : string.Concat(prefix.Trim().Select(ch => Array.IndexOf(invalid, ch) >= 0 ? '_' : ch));

        DirectoryPath = Path.Combine(
            Path.GetTempPath(),
            "ImtCommonTests",
            $"{sanitizedPrefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
    }

    /// <summary>Full path to the isolated temporary directory.</summary>
    public string DirectoryPath { get; }

    /// <summary>Resolves a relative path within <see cref="DirectoryPath"/> and guards against path escape.</summary>
    public string GetPath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ObjectDisposedException.ThrowIf(_disposed, this);

        string fullRoot = Path.GetFullPath(DirectoryPath);
        string combined = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        string rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(combined, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Relative path '{relativePath}' escapes temp directory scope.", nameof(relativePath));
        }

        return combined;
    }

    /// <summary>Creates a subdirectory relative to <see cref="DirectoryPath"/> and returns its full path.</summary>
    public string CreateDirectory(string relativePath)
    {
        string path = GetPath(relativePath);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Creates or overwrites a UTF-8 text file relative to <see cref="DirectoryPath"/>.</summary>
    public string CreateFile(string relativePath, string content = "")
    {
        ArgumentNullException.ThrowIfNull(content);
        string path = GetPath(relativePath);
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Deletes the temporary directory and all contents recursively.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!Directory.Exists(DirectoryPath))
        {
            return;
        }

        try
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup if a handle lingers briefly on Windows.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup when read-only test files are left behind.
        }
    }
}
