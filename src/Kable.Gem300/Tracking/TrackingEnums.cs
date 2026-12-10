namespace Kable.Gem300.Tracking;

/// <summary>
/// SEMI E116 Equipment Performance Tracking (EPT) equipment/module states.
/// </summary>
public enum E116EptState
{
    NoState = 0,
    Idle = 1,
    Busy = 2,
    Blocked = 3
}

/// <summary>
/// SEMI E116 EPT task classification reported while equipment or a module is Busy/Blocked.
/// </summary>
public enum E116TaskType
{
    None = 0,
    Process = 1,
    Transfer = 2,
    Setup = 3,
    Maintenance = 4,
    Inspection = 5,
    Custom = 6
}

/// <summary>
/// SEMI E157 Module Process Tracking (MPT) chamber/module execution states.
/// </summary>
public enum E157ModuleProcessState
{
    Idle = 0,
    Setup = 1,
    Ready = 2,
    Executing = 3,
    Pause = 4,
    Aborted = 5
}
