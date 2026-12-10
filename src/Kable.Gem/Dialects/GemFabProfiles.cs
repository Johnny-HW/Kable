namespace Kable.Gem.Dialects;

/// <summary>
/// Factory presets for common 200mm E30 and 300mm GEM300 fab equipment dialects.
/// </summary>
public static class GemFabProfiles
{
    /// <summary>
    /// Returns SEMI E30 200mm defaults (U2 IDs, 12-byte clock, standard E30 message set).
    /// </summary>
    public static GemOptions Fab200mm() => new()
    {
        Dialect = new GemDialectOptions
        {
            IdFormat = GemIdFormat.U2,
            ClockFormat = GemClockFormat.Format12,
            S6F11RequireReply = true,
            ReportDefinitionPolicy = GemReportDefinitionPolicy.Overwrite,
            AutoInitiateS1F13 = true,
            StrictDeviceIdValidation = false,
            EnableGem300 = false,
            EnableFormattedRecipes = false,
            EnableEnhancedRemoteCommands = false,
            EnableFdcTrace = false
        }
    };

    /// <summary>
    /// Returns 300mm GEM300 defaults (U4 IDs, 16-byte clock, Formatted Recipe, S2F49, and FDC Trace enabled).
    /// </summary>
    public static GemOptions Fab300mm() => new()
    {
        Dialect = new GemDialectOptions
        {
            IdFormat = GemIdFormat.U4,
            ClockFormat = GemClockFormat.Format16,
            S6F11RequireReply = true,
            ReportDefinitionPolicy = GemReportDefinitionPolicy.Overwrite,
            AutoInitiateS1F13 = true,
            StrictDeviceIdValidation = false,
            EnableGem300 = true,
            EnableFormattedRecipes = true,
            EnableEnhancedRemoteCommands = true,
            EnableFdcTrace = true
        }
    };
}
