namespace Kable.Gem.Spooling;

using System;
using System.IO;

/// <summary>
/// Validates that SQLite WAL spool database paths target local filesystems or in-memory databases.
/// </summary>
internal static class GemSpoolPathValidator
{
    private const string LocalRequiredMessage = "SQLite WAL requires a local filesystem path.";

    public static void ValidateLocalPath(string databasePath, Func<string, DriveType>? driveTypeResolver = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        if (databasePath.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException($"Spool database path contains null characters. {LocalRequiredMessage}", nameof(databasePath));
        }

        if (IsInMemoryPath(databasePath))
        {
            return;
        }

        string normalizedInput = NormalizeFileUriIfApplicable(databasePath);

        if (IsUncOrNetworkPrefix(normalizedInput))
        {
            throw new ArgumentException($"UNC or network path '{databasePath}' is not supported. {LocalRequiredMessage}", nameof(databasePath));
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(normalizedInput);
        }
        catch (NotSupportedException ex)
        {
            throw new ArgumentException($"Invalid spool database path '{databasePath}'. {LocalRequiredMessage}", nameof(databasePath), ex);
        }

        if (IsUncOrNetworkPrefix(fullPath))
        {
            throw new ArgumentException($"UNC or network path '{databasePath}' is not supported. {LocalRequiredMessage}", nameof(databasePath));
        }

        string? root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root))
        {
            DriveType driveType = driveTypeResolver is not null
                ? driveTypeResolver(root)
                : ResolveDriveType(root);

            if (driveType == DriveType.Network)
            {
                throw new ArgumentException($"Mapped network drive '{root}' is not supported. {LocalRequiredMessage}", nameof(databasePath));
            }
        }
    }

    internal static bool IsInMemoryPath(string path)
        => string.Equals(path, ":memory:", StringComparison.OrdinalIgnoreCase) ||
           path.StartsWith("file::memory:", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeFileUriIfApplicable(string databasePath)
    {
        if (!databasePath.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return databasePath;
        }

        if (databasePath.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            !databasePath.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Remote file URI '{databasePath}' is not supported. {LocalRequiredMessage}", nameof(databasePath));
        }

        if (Uri.TryCreate(databasePath, UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase))
        {
            if (uri.IsUnc || !string.IsNullOrEmpty(uri.Host))
            {
                throw new ArgumentException($"Remote file URI '{databasePath}' is not supported. {LocalRequiredMessage}", nameof(databasePath));
            }

            return uri.LocalPath;
        }

        return databasePath;
    }

    private static bool IsUncOrNetworkPrefix(string path)
        => path.StartsWith(@"\\", StringComparison.Ordinal) ||
           path.StartsWith("//", StringComparison.Ordinal);

    private static DriveType ResolveDriveType(string root)
    {
        try
        {
            return new DriveInfo(root).DriveType;
        }
        catch (ArgumentException)
        {
            return DriveType.Unknown;
        }
    }
}
