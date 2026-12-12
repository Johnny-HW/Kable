namespace Kable.Gem;

using System;
using Kable.Gem.Abstractions;
using Kable.Gem.Dialects;
using Kable.Gem.Spooling;
using Kable.Gem.States;

/// <summary>
/// Configuration options for a SEMI E30 GEM equipment node.
/// </summary>
public sealed class GemOptions
{
    public const long DefaultSpoolJournalSizeLimitBytes = 16L * 1024 * 1024;
    public const long DefaultMaxMultiBlockLength = 1024L * 1024;

    public string ModelName { get; set; } = "Kable.Gem";
    public string SoftwareRevision { get; set; } = "3.0.2";
    public ushort DeviceId { get; set; }
    public TimeSpan EstablishCommDelay { get; set; } = TimeSpan.FromSeconds(10);
    public GemControlState DefaultControlState { get; set; } = GemControlState.OnlineRemote;
    public int MaxSpoolTransmit { get; set; }
    public int MaxSpoolCount { get; set; } = 10_000;
    public GemSpoolFullPolicy SpoolFullPolicy { get; set; } = GemSpoolFullPolicy.Overwrite;
    public string? SpoolDatabasePath { get; set; }
    public long SpoolJournalSizeLimitBytes { get; set; } = DefaultSpoolJournalSizeLimitBytes;
    public long MaxMultiBlockLength { get; set; } = DefaultMaxMultiBlockLength;
    public TimeProvider? TimeProvider { get; set; }
    public GemDialectOptions Dialect { get; set; } = new();
    public bool RegisterDevelopmentDefaults { get; set; } = true;

    /// <summary>
    /// Validates option bounds and local filesystem constraints for SQLite WAL spooling.
    /// </summary>
    public void Validate()
        => ValidateValues(MaxSpoolCount, MaxSpoolTransmit, SpoolJournalSizeLimitBytes, MaxMultiBlockLength, SpoolFullPolicy, SpoolDatabasePath);

    private static void ValidateValues(
        int maxSpoolCount,
        int maxSpoolTransmit,
        long spoolJournalSizeLimitBytes,
        long maxMultiBlockLength,
        GemSpoolFullPolicy spoolFullPolicy,
        string? spoolDatabasePath)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSpoolCount, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxSpoolTransmit);
        ArgumentOutOfRangeException.ThrowIfNegative(spoolJournalSizeLimitBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxMultiBlockLength);

        if (!Enum.IsDefined(spoolFullPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(spoolFullPolicy), spoolFullPolicy, "Unsupported spool full policy.");
        }

        if (!string.IsNullOrWhiteSpace(spoolDatabasePath))
        {
            GemSpoolPathValidator.ValidateLocalPath(spoolDatabasePath);
        }
    }
}
