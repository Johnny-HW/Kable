namespace Kable.Gem300.E40;

/// <summary>
/// SEMI E40 Process Job state model.
/// </summary>
public enum E40ProcessJobState
{
    Queued = 0,
    SettingUp = 1,
    WaitingForStart = 2,
    Processing = 3,
    ProcessComplete = 4,
    Pausing = 6,
    Paused = 7,
    Stopping = 8,
    Aborting = 9,
    Complete = 10
}

/// <summary>
/// SEMI E40 S16F5 Process Job command codes.
/// </summary>
public enum E40ProcessJobCommand
{
    Start = 1,
    Pause = 2,
    Resume = 3,
    Stop = 4,
    Abort = 5,
    Cancel = 6
}

/// <summary>
/// SEMI E40 material format codes (MF) in PRJobCreateEnh / PRJobMultiCreate.
/// </summary>
public enum E40MaterialFormat : byte
{
    Carriers = 0x0D,
    Substrates = 0x0E
}

/// <summary>
/// SEMI E40 recipe specification method codes (PRRECIPEMETHOD).
/// </summary>
public enum E40RecipeMethod : byte
{
    RecipeOnly = 1,
    RecipeWithVariableTuning = 2
}
