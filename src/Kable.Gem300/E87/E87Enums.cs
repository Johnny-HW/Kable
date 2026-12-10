namespace Kable.Gem300.E87;

/// <summary>
/// SEMI E87 Load Port transfer state model.
/// </summary>
public enum E87TransferState
{
    OutOfService = 0,
    InService = 1,
    TransferBlocked = 2,
    ReadyToLoad = 3,
    ReadyToUnload = 4
}

/// <summary>
/// SEMI E87 Load Port access mode.
/// </summary>
public enum E87AccessMode
{
    Manual = 0,
    Auto = 1
}

/// <summary>
/// SEMI E87 Load Port reservation state.
/// </summary>
public enum E87ReservationState
{
    NotReserved = 0,
    Reserved = 1
}

/// <summary>
/// SEMI E87 Load Port carrier association state.
/// </summary>
public enum E87AssociationState
{
    NotAssociated = 0,
    Associated = 1
}

/// <summary>
/// SEMI E87 Carrier ID verification state.
/// </summary>
public enum E87CarrierIdStatus
{
    IdNotRead = 0,
    WaitingForHost = 1,
    IdVerificationOk = 2,
    IdVerificationFailed = 3
}

/// <summary>
/// SEMI E87 Carrier slot map verification state.
/// </summary>
public enum E87SlotMapStatus
{
    SlotMapNotRead = 0,
    WaitingForHost = 1,
    SlotMapVerificationOk = 2,
    SlotMapVerificationFailed = 3
}

/// <summary>
/// SEMI E87 Carrier substrate accessing state.
/// </summary>
public enum E87AccessingStatus
{
    NotAccessed = 0,
    InAccess = 1,
    CarrierComplete = 2,
    CarrierStopped = 3
}

/// <summary>
/// SEMI E87 slot occupancy state codes.
/// </summary>
public enum E87SlotState
{
    Undefined = 0,
    Empty = 1,
    NotEmpty = 2,
    CorrectlyOccupied = 3,
    DoubleSlotted = 4,
    CrossSlotted = 5
}

/// <summary>
/// SEMI E87 S3F18 / S3F26 Carrier Action Acknowledge (CAACK) codes.
/// </summary>
public enum E87Caack
{
    Ok = 0,
    InvalidCommand = 1,
    CannotPerformNow = 2,
    InvalidDataOrArgument = 3,
    CarrierWillBeCancelled = 4,
    Rejected = 5,
    PerformedWithErrors = 6
}
