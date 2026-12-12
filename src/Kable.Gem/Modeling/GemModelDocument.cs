namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Supported fab equipment baseline profiles for declarative GEM models.
/// </summary>
public enum GemModelProfile
{
    Fab200mm = 0,
    Fab300mm = 1,
    Fab200mmLegacy = 2
}

/// <summary>
/// Optional dialect overrides layered on top of a <see cref="GemModelProfile"/> preset.
/// </summary>
public sealed record GemDialectOverride
{
    public GemIdFormat? IdFormat { get; init; }
    public GemClockFormat? ClockFormat { get; init; }
    public bool? S6F11RequireReply { get; init; }
    public GemReportDefinitionPolicy? ReportDefinitionPolicy { get; init; }
    public bool? AutoInitiateS1F13 { get; init; }
    public bool? EnableEnhancedRemoteCommands { get; init; }
    public bool? EnableFormattedRecipes { get; init; }
    public bool? StrictDeviceIdValidation { get; init; }
    public bool? EnableGem300 { get; init; }
    public bool? EnableFdcTrace { get; init; }
    public bool? EnableLegacyMessages { get; init; }

    /// <summary>
    /// Applies any explicitly configured overrides to <paramref name="target"/>.
    /// </summary>
    public void ApplyTo(GemDialectOptions target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IdFormat.HasValue)
        {
            target.IdFormat = IdFormat.Value;
        }

        if (ClockFormat.HasValue)
        {
            target.ClockFormat = ClockFormat.Value;
        }

        if (S6F11RequireReply.HasValue)
        {
            target.S6F11RequireReply = S6F11RequireReply.Value;
        }

        if (ReportDefinitionPolicy.HasValue)
        {
            target.ReportDefinitionPolicy = ReportDefinitionPolicy.Value;
        }

        if (AutoInitiateS1F13.HasValue)
        {
            target.AutoInitiateS1F13 = AutoInitiateS1F13.Value;
        }

        if (EnableEnhancedRemoteCommands.HasValue)
        {
            target.EnableEnhancedRemoteCommands = EnableEnhancedRemoteCommands.Value;
        }

        if (EnableFormattedRecipes.HasValue)
        {
            target.EnableFormattedRecipes = EnableFormattedRecipes.Value;
        }

        if (StrictDeviceIdValidation.HasValue)
        {
            target.StrictDeviceIdValidation = StrictDeviceIdValidation.Value;
        }

        if (EnableGem300.HasValue)
        {
            target.EnableGem300 = EnableGem300.Value;
        }

        if (EnableFdcTrace.HasValue)
        {
            target.EnableFdcTrace = EnableFdcTrace.Value;
        }

        if (EnableLegacyMessages.HasValue)
        {
            target.EnableLegacyMessages = EnableLegacyMessages.Value;
        }
    }
}

/// <summary>
/// Declarative Status Variable (SVID) or Data Variable (DVID) entry.
/// </summary>
public sealed record GemModelVariable(
    GemId Id,
    string Name,
    SecsItemFormat Format = SecsItemFormat.Ascii,
    string Units = "",
    SecsItem? DefaultValue = null);

/// <summary>
/// Declarative Equipment Constant (ECID) entry with optional bounds.
/// </summary>
public sealed record GemModelEcid(
    GemId Id,
    string Name,
    SecsItemFormat Format = SecsItemFormat.U4,
    string Units = "",
    SecsItem? DefaultValue = null,
    SecsItem? MinValue = null,
    SecsItem? MaxValue = null);

/// <summary>
/// Declarative Collection Event (CEID) entry.
/// </summary>
public sealed record GemModelEvent(
    GemId Ceid,
    string Name,
    bool EnabledByDefault = true);

/// <summary>
/// Declarative Data Report (RPTID) mapped to variable IDs.
/// </summary>
public sealed record GemModelReport(
    GemId Rptid,
    IReadOnlyList<GemId> VariableIds);

/// <summary>
/// Declarative Collection Event to Report link (CEID -> RPTIDs).
/// </summary>
public sealed record GemModelEventLink(
    GemId Ceid,
    IReadOnlyList<GemId> ReportIds);

/// <summary>
/// Declarative Alarm (ALID) entry.
/// </summary>
public sealed record GemModelAlarm(
    GemId Id,
    string Text,
    byte Code = 0,
    bool EnabledByDefault = true,
    GemId? SetEventId = null,
    GemId? ClearEventId = null);

/// <summary>
/// Declarative host remote command (S2F41 / S2F49) metadata entry.
/// </summary>
public sealed record GemModelRemoteCommand(
    string Name,
    string Description = "",
    IReadOnlyList<string>? Parameters = null);

/// <summary>
/// Optional GEM300 object type metadata declaration (E39/E87/E40/E90/E94).
/// </summary>
public sealed record Gem300ObjectTypeMetadata(
    string TypeName,
    IReadOnlyList<string>? Attributes = null);

/// <summary>
/// Optional GEM300 load port metadata declaration (E87).
/// </summary>
public sealed record Gem300LoadPortMetadata(
    string PortId,
    byte PortNumber = 1,
    int Capacity = 25,
    string AccessMode = "Auto");

/// <summary>
/// Optional GEM300 process module metadata declaration.
/// </summary>
public sealed record Gem300ProcessModuleMetadata(
    string ModuleId,
    string Name = "",
    int Capacity = 1);

/// <summary>
/// Optional GEM300 metadata block inside a declarative GEM model.
/// </summary>
public sealed record Gem300ModelMetadata
{
    public IReadOnlyList<Gem300ObjectTypeMetadata> ObjectTypes { get; init; } = [];
    public IReadOnlyList<Gem300LoadPortMetadata> LoadPorts { get; init; } = [];
    public IReadOnlyList<Gem300ProcessModuleMetadata> ProcessModules { get; init; } = [];
}

/// <summary>
/// Root declarative GEM equipment model parsed from <c>gem-model.yaml</c>.
/// </summary>
public sealed record GemModelDocument
{
    public GemModelProfile? Profile { get; init; }
    public string? ModelName { get; init; }
    public string? SoftwareRevision { get; init; }
    public ushort? DeviceId { get; init; }
    public GemDialectOverride? Dialect { get; init; }
    public IReadOnlyList<GemModelVariable> Svids { get; init; } = [];
    public IReadOnlyList<GemModelVariable> Dvids { get; init; } = [];
    public IReadOnlyList<GemModelEcid> Ecids { get; init; } = [];
    public IReadOnlyList<GemModelEvent> Ceids { get; init; } = [];
    public IReadOnlyList<GemModelReport> Reports { get; init; } = [];
    public IReadOnlyList<GemModelEventLink> EventLinks { get; init; } = [];
    public IReadOnlyList<GemModelAlarm> Alarms { get; init; } = [];
    public IReadOnlyList<GemModelRemoteCommand> RemoteCommands { get; init; } = [];
    public IReadOnlyDictionary<string, GemId> Roles { get; init; } = new Dictionary<string, GemId>(StringComparer.Ordinal);
    public Gem300ModelMetadata? Gem300 { get; init; }

    /// <summary>
    /// Resolves the effective <see cref="GemDialectOptions"/> by combining <see cref="Profile"/> and <see cref="Dialect"/>.
    /// </summary>
    public GemDialectOptions ResolveDialect()
    {
        GemDialectOptions options = Profile switch
        {
            GemModelProfile.Fab200mm => GemFabProfiles.Fab200mm().Dialect,
            GemModelProfile.Fab200mmLegacy => GemFabProfiles.Fab200mmLegacy().Dialect,
            _ => GemFabProfiles.Fab300mm().Dialect
        };

        Dialect?.ApplyTo(options);
        return options;
    }

    /// <summary>
    /// Creates a configured <see cref="GemOptions"/> instance reflecting this document's profile, dialect, and identity fields.
    /// </summary>
    public GemOptions ToGemOptions(GemOptions? baseOptions = null)
    {
        GemOptions target = baseOptions ?? new GemOptions();
        if (!string.IsNullOrWhiteSpace(ModelName))
        {
            target.ModelName = ModelName;
        }

        if (!string.IsNullOrWhiteSpace(SoftwareRevision))
        {
            target.SoftwareRevision = SoftwareRevision;
        }

        if (DeviceId.HasValue)
        {
            target.DeviceId = DeviceId.Value;
        }

        target.Dialect = ResolveDialect();
        return target;
    }
}
