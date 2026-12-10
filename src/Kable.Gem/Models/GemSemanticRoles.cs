namespace Kable.Gem.Models;

/// <summary>
/// Standard symbolic role identifiers for SEMI E30 and GEM300 variables, constants, and events.
/// </summary>
public static class GemSemanticRoles
{
    public const string Clock = "E30.Clock";
    public const string ControlState = "E30.ControlState";
    public const string PreviousControlState = "E30.PreviousControlState";
    public const string ProcessState = "E30.ProcessState";
    public const string PreviousProcessState = "E30.PreviousProcessState";
    public const string CommState = "E30.CommState";
    public const string SpoolState = "E30.SpoolState";
    public const string EventsEnabled = "E30.EventsEnabled";
    public const string AlarmsEnabled = "E30.AlarmsEnabled";
    public const string AlarmsSet = "E30.AlarmsSet";
    public const string EstablishCommTimeout = "E30.EstablishCommTimeout";
    public const string TimeFormat = "E30.TimeFormat";
    public const string MaxSpoolTransmit = "E30.MaxSpoolTransmit";
    public const string OverwriteSpool = "E30.OverwriteSpool";
    public const string DeviceId = "E30.DeviceId";

    public static class Event
    {
        public const string ControlStateLocal = "E30.Event.ControlStateLocal";
        public const string ControlStateRemote = "E30.Event.ControlStateRemote";
        public const string ProcessStateChanged = "E30.Event.ProcessStateChanged";
        public const string EquipmentOffline = "E30.Event.EquipmentOffline";
    }

    public static class E87
    {
        public const string LoadPortState = "E87.LoadPortState";
        public const string TransferState = "E87.TransferState";
        public const string CarrierIdStatus = "E87.CarrierIdStatus";
        public const string SlotMapStatus = "E87.SlotMapStatus";
        public const string AccessMode = "E87.AccessMode";
        public const string CarrierId = "E87.CarrierId";
        public const string PortId = "E87.PortId";
        public const string SlotMap = "E87.SlotMap";
        public const string Capacity = "E87.Capacity";
        public const string CarrierArrived = "E87.Event.CarrierArrived";
        public const string CarrierRemoved = "E87.Event.CarrierRemoved";
        public const string CarrierIdRead = "E87.Event.CarrierIdRead";
        public const string CarrierIdVerified = "E87.Event.CarrierIdVerified";
        public const string SlotMapVerified = "E87.Event.SlotMapVerified";
        public const string LoadPortReadyToLoad = "E87.Event.LoadPortReadyToLoad";
        public const string LoadPortReadyToUnload = "E87.Event.LoadPortReadyToUnload";
        public const string TransferBlocked = "E87.Event.TransferBlocked";
        public const string OutOfService = "E87.Event.OutOfService";
        public const string InService = "E87.Event.InService";
    }

    public static class E40
    {
        public const string ProcessJobState = "E40.ProcessJobState";
        public const string ProcessJobId = "E40.ProcessJobId";
        public const string RecipeId = "E40.RecipeId";
        public const string MaterialList = "E40.MaterialList";
        public const string ProcessJobCreated = "E40.Event.ProcessJobCreated";
        public const string ProcessJobStarted = "E40.Event.ProcessJobStarted";
        public const string ProcessJobPaused = "E40.Event.ProcessJobPaused";
        public const string ProcessJobResumed = "E40.Event.ProcessJobResumed";
        public const string ProcessJobCompleted = "E40.Event.ProcessJobCompleted";
        public const string ProcessJobAborted = "E40.Event.ProcessJobAborted";
        public const string ProcessJobStopped = "E40.Event.ProcessJobStopped";
    }

    public static class E94
    {
        public const string ControlJobState = "E94.ControlJobState";
        public const string ControlJobId = "E94.ControlJobId";
        public const string CurrentControlJob = "E94.CurrentControlJob";
        public const string QueuedControlJobs = "E94.QueuedControlJobs";
        public const string ControlJobCreated = "E94.Event.ControlJobCreated";
        public const string ControlJobSelected = "E94.Event.ControlJobSelected";
        public const string ControlJobStarted = "E94.Event.ControlJobStarted";
        public const string ControlJobPaused = "E94.Event.ControlJobPaused";
        public const string ControlJobResumed = "E94.Event.ControlJobResumed";
        public const string ControlJobCompleted = "E94.Event.ControlJobCompleted";
        public const string ControlJobAborted = "E94.Event.ControlJobAborted";
        public const string ControlJobStopped = "E94.Event.ControlJobStopped";
    }

    public static class E90
    {
        public const string SubstrateState = "E90.SubstrateState";
        public const string SubstrateId = "E90.SubstrateId";
        public const string SubstrateLocation = "E90.SubstrateLocation";
        public const string LotId = "E90.LotId";
        public const string SubstrateCreated = "E90.Event.SubstrateCreated";
        public const string SubstrateLocationChanged = "E90.Event.SubstrateLocationChanged";
        public const string SubstrateProcessingStarted = "E90.Event.SubstrateProcessingStarted";
        public const string SubstrateProcessingCompleted = "E90.Event.SubstrateProcessingCompleted";
        public const string SubstrateRemoved = "E90.Event.SubstrateRemoved";
    }

    public static class E116
    {
        public const string EptState = "E116.EptState";
        public const string PreviousEptState = "E116.PreviousEptState";
        public const string BlockedReason = "E116.BlockedReason";
        public const string TaskName = "E116.TaskName";
        public const string EptStateChanged = "E116.Event.EptStateChanged";
        public const string EptBlocked = "E116.Event.EptBlocked";
        public const string EptUnblocked = "E116.Event.EptUnblocked";
    }

    public static class E157
    {
        public const string StepId = "E157.StepId";
        public const string StepName = "E157.StepName";
        public const string ChamberId = "E157.ChamberId";
        public const string RecipeStepNumber = "E157.RecipeStepNumber";
        public const string RecipeStepStarted = "E157.Event.RecipeStepStarted";
        public const string RecipeStepCompleted = "E157.Event.RecipeStepCompleted";
        public const string ModuleProcessStarted = "E157.Event.ModuleProcessStarted";
        public const string ModuleProcessCompleted = "E157.Event.ModuleProcessCompleted";
    }
}
