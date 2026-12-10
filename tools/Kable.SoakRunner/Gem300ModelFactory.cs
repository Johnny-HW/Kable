namespace Kable.SoakRunner;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Abstractions;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

internal static class Gem300ModelFactory
{
    public const uint SoakSeqDvid = 3901;
    public const uint SoakReportId = 199;
    public const uint SoakStepCeid = 5901;
    public const uint ChamberAlarmId = 9001;

    public static async Task<GemModelDocument> LoadOrCreateDefaultAsync(string? modelPath, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(modelPath))
        {
            GemModelDocument loaded = await GemModelYamlLoader.LoadFromFileAsync(modelPath, ct);
            GemModelValidationResult validation = GemModelValidator.Validate(loaded);
            if (!validation.IsValid)
            {
                throw new GemModelValidationException(validation);
            }

            return loaded;
        }

        return CreateDefaultDocument();
    }

    public static void EnsureSoakHooks(IGemEngine gem)
    {
        if (!gem.Variables.TryGetDefinition(SoakSeqDvid, out _))
        {
            gem.Variables.RegisterDvid(SoakSeqDvid, "SoakSeq", SecsItemFormat.U4);
        }

        if (!gem.Events.TryGetEvent(SoakStepCeid, out _))
        {
            gem.Events.RegisterEvent(new GemEventDefinition(SoakStepCeid, "SoakStep"));
            gem.Events.DefineReports([new GemReportDefinition(SoakReportId, [SoakSeqDvid])]);
            gem.Events.LinkEventReports([(SoakStepCeid, [SoakReportId])]);
        }

        bool hasAlarm = false;
        IReadOnlyList<GemId> enabledAlarms = gem.Alarms.GetEnabledAlarmIds();
        for (int i = 0; i < enabledAlarms.Count; i++)
        {
            if (enabledAlarms[i] == ChamberAlarmId)
            {
                hasAlarm = true;
                break;
            }
        }

        if (!hasAlarm)
        {
            gem.Alarms.RegisterAlarm(new GemAlarmDefinition(ChamberAlarmId, "SoakChamberFault", Code: 1));
        }
    }

    private static GemModelDocument CreateDefaultDocument()
    {
        var roles = new Dictionary<string, GemId>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E87.LoadPortState] = 3101,
            [GemSemanticRoles.E87.TransferState] = 3102,
            [GemSemanticRoles.E87.CarrierIdStatus] = 3103,
            [GemSemanticRoles.E87.SlotMapStatus] = 3104,
            [GemSemanticRoles.E87.AccessMode] = 3105,
            [GemSemanticRoles.E87.CarrierId] = 3106,
            [GemSemanticRoles.E87.PortId] = 3107,
            [GemSemanticRoles.E87.SlotMap] = 3108,
            [GemSemanticRoles.E87.Capacity] = 3109,
            [GemSemanticRoles.E87.CarrierArrived] = 5101,
            [GemSemanticRoles.E87.CarrierRemoved] = 5102,
            [GemSemanticRoles.E87.CarrierIdRead] = 5103,
            [GemSemanticRoles.E87.CarrierIdVerified] = 5104,
            [GemSemanticRoles.E87.SlotMapVerified] = 5105,
            [GemSemanticRoles.E87.LoadPortReadyToLoad] = 5106,
            [GemSemanticRoles.E87.LoadPortReadyToUnload] = 5107,
            [GemSemanticRoles.E87.TransferBlocked] = 5108,
            [GemSemanticRoles.E40.ProcessJobState] = 3201,
            [GemSemanticRoles.E40.ProcessJobId] = 3202,
            [GemSemanticRoles.E40.RecipeId] = 3203,
            [GemSemanticRoles.E40.MaterialList] = 3204,
            [GemSemanticRoles.E40.ProcessJobCreated] = 5201,
            [GemSemanticRoles.E40.ProcessJobStarted] = 5202,
            [GemSemanticRoles.E40.ProcessJobCompleted] = 5205,
            [GemSemanticRoles.E94.ControlJobState] = 3301,
            [GemSemanticRoles.E94.ControlJobId] = 3302,
            [GemSemanticRoles.E94.CurrentControlJob] = 3303,
            [GemSemanticRoles.E94.QueuedControlJobs] = 3304,
            [GemSemanticRoles.E94.ControlJobCreated] = 5301,
            [GemSemanticRoles.E94.ControlJobStarted] = 5303,
            [GemSemanticRoles.E94.ControlJobCompleted] = 5306,
            [GemSemanticRoles.E90.SubstrateState] = 3401,
            [GemSemanticRoles.E90.SubstrateId] = 3402,
            [GemSemanticRoles.E90.SubstrateLocation] = 3403,
            [GemSemanticRoles.E90.LotId] = 3404,
            [GemSemanticRoles.E90.SubstrateCreated] = 5401,
            [GemSemanticRoles.E90.SubstrateLocationChanged] = 5402,
            [GemSemanticRoles.E90.SubstrateProcessingStarted] = 5403,
            [GemSemanticRoles.E90.SubstrateProcessingCompleted] = 5404,
            [GemSemanticRoles.E90.SubstrateRemoved] = 5405,
            [GemSemanticRoles.E116.EptState] = 3501,
            [GemSemanticRoles.E116.PreviousEptState] = 3502,
            [GemSemanticRoles.E116.BlockedReason] = 3503,
            [GemSemanticRoles.E116.TaskName] = 3504,
            [GemSemanticRoles.E116.EptStateChanged] = 5501,
            [GemSemanticRoles.E157.StepId] = 3601,
            [GemSemanticRoles.E157.StepName] = 3602,
            [GemSemanticRoles.E157.ChamberId] = 3603,
            [GemSemanticRoles.E157.RecipeStepNumber] = 3604,
            [GemSemanticRoles.E157.RecipeStepStarted] = 5601,
            [GemSemanticRoles.E157.RecipeStepCompleted] = 5602,
            [GemSemanticRoles.E157.ModuleProcessStarted] = 5603,
            [GemSemanticRoles.E157.ModuleProcessCompleted] = 5604
        };

        GemModelEvent[] ceids =
        [
            new(5101, "CarrierArrived"),
            new(5102, "CarrierRemoved"),
            new(5104, "CarrierIdVerified"),
            new(5105, "SlotMapVerified"),
            new(5106, "LoadPortReadyToLoad"),
            new(5107, "LoadPortReadyToUnload"),
            new(5108, "TransferBlocked"),
            new(5201, "ProcessJobCreated"),
            new(5202, "ProcessJobStarted"),
            new(5205, "ProcessJobCompleted"),
            new(5301, "ControlJobCreated"),
            new(5303, "ControlJobStarted"),
            new(5306, "ControlJobCompleted"),
            new(5401, "SubstrateCreated"),
            new(5402, "SubstrateLocationChanged"),
            new(5403, "SubstrateProcessingStarted"),
            new(5404, "SubstrateProcessingCompleted"),
            new(5405, "SubstrateRemoved"),
            new(5501, "EptStateChanged"),
            new(5601, "RecipeStepStarted"),
            new(5602, "RecipeStepCompleted"),
            new(5603, "ModuleProcessStarted"),
            new(5604, "ModuleProcessCompleted")
        ];

        return new GemModelDocument
        {
            Profile = GemModelProfile.Fab300mm,
            ModelName = "KABLE-SOAK-EQ",
            SoftwareRevision = "3.0.2",
            DeviceId = 10,
            Ceids = ceids,
            Roles = roles,
            Alarms = [new GemModelAlarm(ChamberAlarmId, "SoakChamberFault", Code: 1, EnabledByDefault: true)],
            Gem300 = new Gem300ModelMetadata
            {
                LoadPorts =
                [
                    new Gem300LoadPortMetadata("LP1", PortNumber: 1, Capacity: 2, AccessMode: "Auto"),
                    new Gem300LoadPortMetadata("LP2", PortNumber: 2, Capacity: 2, AccessMode: "Auto")
                ],
                ProcessModules =
                [
                    new Gem300ProcessModuleMetadata("PM1", "ProcessChamber", 1),
                    new Gem300ProcessModuleMetadata("Align1", "Transfer", 1)
                ]
            }
        };
    }
}
