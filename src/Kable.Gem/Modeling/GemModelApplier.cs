namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Dialects;
using Kable.Gem.Models;

/// <summary>
/// Summary of entries applied to an <see cref="IGemEngine"/> by <see cref="GemModelApplier"/>.
/// </summary>
public sealed record GemModelApplyResult(
    GemDialectOptions ResolvedDialect,
    int VariableCount,
    int EventCount,
    int ReportCount,
    int EventLinkCount,
    int AlarmCount,
    int RemoteCommandCount,
    int RoleBindingCount);

/// <summary>
/// Applies validated <see cref="GemModelDocument"/> definitions onto an <see cref="IGemEngine"/>.
/// </summary>
public static class GemModelApplier
{
    public static GemOptions CreateOptions(GemModelDocument document, GemOptions? baseOptions = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.ToGemOptions(baseOptions);
    }

    public static GemModelApplyResult Apply(
        GemModelDocument document,
        IGemEngine engine,
        Func<GemModelRemoteCommand, Func<GemRemoteCommandRequest, CancellationToken, Task<GemRemoteCommandResult>>>? commandHandlerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(engine);

        GemModelValidationResult validation = GemModelValidator.Validate(document);
        if (!validation.IsValid)
        {
            throw new GemModelValidationException(validation);
        }

        GemDialectOptions resolvedDialect = document.ResolveDialect();
        CopyDialect(resolvedDialect, engine.Options.Dialect);
        engine.Clock.ClockFormat = resolvedDialect.ClockFormat;
        engine.Router.ValidateDeviceId = resolvedDialect.StrictDeviceIdValidation;

        if (!string.IsNullOrWhiteSpace(document.ModelName))
        {
            engine.Options.ModelName = document.ModelName;
        }

        if (!string.IsNullOrWhiteSpace(document.SoftwareRevision))
        {
            engine.Options.SoftwareRevision = document.SoftwareRevision;
        }

        if (document.DeviceId.HasValue)
        {
            engine.Options.DeviceId = document.DeviceId.Value;
            if (document.DeviceId.Value > 0)
            {
                engine.Router.ExpectedDeviceId = document.DeviceId.Value;
            }
        }

        foreach (KeyValuePair<string, GemId> role in document.Roles)
        {
            engine.Roles.Bind(role.Key, role.Value);
        }

        for (int i = 0; i < document.Svids.Count; i++)
        {
            GemModelVariable sv = document.Svids[i];
            engine.Variables.Register(new GemVariableDefinition(
                sv.Id,
                sv.Name,
                sv.Format,
                sv.Units,
                GemVariableKind.Svid,
                sv.DefaultValue));
        }

        for (int i = 0; i < document.Dvids.Count; i++)
        {
            GemModelVariable dv = document.Dvids[i];
            engine.Variables.Register(new GemVariableDefinition(
                dv.Id,
                dv.Name,
                dv.Format,
                dv.Units,
                GemVariableKind.Dvid,
                dv.DefaultValue));
        }

        for (int i = 0; i < document.Ecids.Count; i++)
        {
            GemModelEcid ec = document.Ecids[i];
            engine.Variables.RegisterEcid(new GemVariableDefinition(
                ec.Id,
                ec.Name,
                ec.Format,
                ec.Units,
                GemVariableKind.Ecid,
                ec.DefaultValue,
                ec.MinValue,
                ec.MaxValue));
        }

        for (int i = 0; i < document.Ceids.Count; i++)
        {
            GemModelEvent ev = document.Ceids[i];
            engine.Events.RegisterEvent(new GemEventDefinition(ev.Ceid, ev.Name, ev.EnabledByDefault));
        }

        if (document.Reports.Count > 0)
        {
            GemReportDefinition[] reportDefs = new GemReportDefinition[document.Reports.Count];
            for (int i = 0; i < document.Reports.Count; i++)
            {
                GemModelReport rpt = document.Reports[i];
                reportDefs[i] = new GemReportDefinition(rpt.Rptid, rpt.VariableIds);
            }

            byte drack = engine.Events.DefineReports(reportDefs);
            if (drack != 0)
            {
                throw new InvalidOperationException($"Failed to define model reports (DRACK={drack}).");
            }
        }

        if (document.EventLinks.Count > 0)
        {
            var links = new (GemId Ceid, IReadOnlyList<GemId> ReportIds)[document.EventLinks.Count];
            for (int i = 0; i < document.EventLinks.Count; i++)
            {
                GemModelEventLink link = document.EventLinks[i];
                links[i] = (link.Ceid, link.ReportIds);
            }

            byte lrack = engine.Events.LinkEventReports(links);
            if (lrack != 0)
            {
                throw new InvalidOperationException($"Failed to link model event reports (LRACK={lrack}).");
            }
        }

        for (int i = 0; i < document.Alarms.Count; i++)
        {
            GemModelAlarm alarm = document.Alarms[i];
            engine.Alarms.RegisterAlarm(
                new GemAlarmDefinition(alarm.Id, alarm.Text, alarm.Code, alarm.SetEventId, alarm.ClearEventId),
                alarm.EnabledByDefault);
        }

        for (int i = 0; i < document.RemoteCommands.Count; i++)
        {
            GemModelRemoteCommand cmd = document.RemoteCommands[i];
            if (commandHandlerFactory != null)
            {
                engine.Commands.RegisterHandler(cmd.Name, commandHandlerFactory(cmd));
            }
            else if (!engine.Commands.HasHandler(cmd.Name))
            {
                engine.Commands.RegisterHandler(cmd.Name, CreateDefaultCommandHandler(cmd));
            }
        }

        return new GemModelApplyResult(
            resolvedDialect.Snapshot(),
            document.Svids.Count + document.Dvids.Count + document.Ecids.Count,
            document.Ceids.Count,
            document.Reports.Count,
            document.EventLinks.Count,
            document.Alarms.Count,
            document.RemoteCommands.Count,
            document.Roles.Count);
    }

    private static void CopyDialect(GemDialectOptions source, GemDialectOptions target)
    {
        target.IdFormat = source.IdFormat;
        target.ClockFormat = source.ClockFormat;
        target.S6F11RequireReply = source.S6F11RequireReply;
        target.ReportDefinitionPolicy = source.ReportDefinitionPolicy;
        target.AutoInitiateS1F13 = source.AutoInitiateS1F13;
        target.StrictDeviceIdValidation = source.StrictDeviceIdValidation;
        target.EnableGem300 = source.EnableGem300;
        target.EnableFormattedRecipes = source.EnableFormattedRecipes;
        target.EnableEnhancedRemoteCommands = source.EnableEnhancedRemoteCommands;
        target.EnableFdcTrace = source.EnableFdcTrace;
        target.EnableLegacyMessages = source.EnableLegacyMessages;
    }

    private static Func<GemRemoteCommandRequest, CancellationToken, Task<GemRemoteCommandResult>> CreateDefaultCommandHandler(
        GemModelRemoteCommand command)
    {
        if (command.Parameters is null || command.Parameters.Count == 0)
        {
            return static (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge));
        }

        HashSet<string> allowed = new(command.Parameters, StringComparer.Ordinal);
        return (request, _) =>
        {
            List<GemRemoteCommandParameterAck>? errors = null;
            foreach (string paramName in request.Parameters.Keys)
            {
                if (!allowed.Contains(paramName))
                {
                    errors ??= [];
                    errors.Add(new GemRemoteCommandParameterAck(paramName, Cpack: 1));
                }
            }

            return Task.FromResult(errors is null
                ? new GemRemoteCommandResult(GemHcack.Acknowledge)
                : new GemRemoteCommandResult(GemHcack.InvalidParameter, errors));
        };
    }
}
