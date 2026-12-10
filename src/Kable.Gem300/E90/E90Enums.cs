namespace Kable.Gem300.E90;

/// <summary>
/// SEMI E90 Substrate transport state relative to its source, work, and destination locations.
/// </summary>
public enum E90SubstrateTransportState
{
    AtSource = 0,
    AtWork = 1,
    AtDestination = 2
}

/// <summary>
/// SEMI E90 Substrate processing lifecycle and exception state.
/// </summary>
public enum E90SubstrateProcessingState
{
    NeedsProcessing = 0,
    InProcess = 1,
    Processed = 2,
    Aborted = 3,
    Stopped = 4,
    Rejected = 5,
    Lost = 6,
    Skipped = 7
}

/// <summary>
/// SEMI E90 Substrate ID confirmation status.
/// </summary>
public enum E90SubstrateIdStatus
{
    NotRead = 0,
    WaitingForHost = 1,
    Confirmed = 2,
    ConfirmationFailed = 3
}

/// <summary>
/// SEMI E90 Substrate Location occupancy state.
/// </summary>
public enum E90LocationState
{
    Unoccupied = 0,
    Occupied = 1
}
