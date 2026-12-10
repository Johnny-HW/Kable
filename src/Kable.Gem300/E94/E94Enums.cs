namespace Kable.Gem300.E94;

/// <summary>
/// SEMI E94 Control Job state model.
/// </summary>
public enum E94ControlJobState
{
    Queued = 0,
    Selected = 1,
    WaitingForStart = 2,
    Executing = 3,
    Paused = 4,
    Completed = 5
}

/// <summary>
/// SEMI E94 Control Job start policy.
/// </summary>
public enum E94StartMethod
{
    HostStart = 0,
    AutoStart = 1
}

/// <summary>
/// SEMI E94 Control Job commands supported via E39 S14F13/S14F15 and S16F27.
/// </summary>
public enum E94ControlJobCommand
{
    Start = 1,
    Pause = 2,
    Resume = 3,
    Stop = 4,
    Abort = 5,
    Cancel = 6,
    Deselect = 7,
    Hoq = 8
}

/// <summary>
/// Terminal outcome distinguishing normal completion from stop, abort, or cancel.
/// </summary>
public enum E94CompletionOutcome
{
    None = 0,
    Completed = 1,
    Stopped = 2,
    Aborted = 3,
    Cancelled = 4
}
