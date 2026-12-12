namespace Kable.Gem.Dialects;

/// <summary>
/// Wire encoding format used for SEMI E30 numeric/symbolic identifiers (VID, CEID, RPTID, ALID).
/// </summary>
public enum GemIdFormat
{
    U4 = 0,
    U2 = 1,
    Ascii = 2,
    U1 = 3,
    I2 = 4,
    I4 = 5
}

/// <summary>
/// Timestamp format returned by SEMI E30 S2F17/S2F18 and the Clock status variable.
/// </summary>
public enum GemClockFormat
{
    /// <summary>12-byte SEMI E5 timestamp (<c>YYMMDDhhmmss</c>).</summary>
    Format12 = 0,

    /// <summary>16-byte extended SEMI E5 timestamp (<c>YYYYMMDDhhmmsscc</c>).</summary>
    Format16 = 1
}

/// <summary>
/// Policy applied when S2F33 defines an existing RPTID or S2F35 links an existing CEID.
/// </summary>
public enum GemReportDefinitionPolicy
{
    /// <summary>Replaces any previously defined report or link for the target ID.</summary>
    Overwrite = 0,

    /// <summary>Merges new variable or report IDs into the existing definition without duplicates.</summary>
    Merge = 1
}

/// <summary>
/// Fab-specific SEMI E30/GEM300 wire dialect and behavioral toggles.
/// </summary>
public sealed class GemDialectOptions
{
    public GemIdFormat IdFormat { get; set; } = GemIdFormat.U4;
    public GemClockFormat ClockFormat { get; set; } = GemClockFormat.Format16;
    public bool S6F11RequireReply { get; set; } = true;
    public GemReportDefinitionPolicy ReportDefinitionPolicy { get; set; } = GemReportDefinitionPolicy.Overwrite;
    public bool AutoInitiateS1F13 { get; set; } = true;
    public bool StrictDeviceIdValidation { get; set; }
    public bool EnableGem300 { get; set; } = true;
    public bool EnableFormattedRecipes { get; set; } = true;
    public bool EnableEnhancedRemoteCommands { get; set; } = true;
    public bool EnableFdcTrace { get; set; } = true;
    public bool EnableLegacyMessages { get; set; }

    /// <summary>
    /// Creates an isolated copy of the current dialect options.
    /// </summary>
    public GemDialectOptions Snapshot() => new()
    {
        IdFormat = IdFormat,
        ClockFormat = ClockFormat,
        S6F11RequireReply = S6F11RequireReply,
        ReportDefinitionPolicy = ReportDefinitionPolicy,
        AutoInitiateS1F13 = AutoInitiateS1F13,
        StrictDeviceIdValidation = StrictDeviceIdValidation,
        EnableGem300 = EnableGem300,
        EnableFormattedRecipes = EnableFormattedRecipes,
        EnableEnhancedRemoteCommands = EnableEnhancedRemoteCommands,
        EnableFdcTrace = EnableFdcTrace,
        EnableLegacyMessages = EnableLegacyMessages
    };
}
