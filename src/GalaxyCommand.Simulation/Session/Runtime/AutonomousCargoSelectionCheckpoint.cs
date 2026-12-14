namespace GalaxyCommand.Simulation;

/// <summary>The current cargo selection result exposed for a player-owned autonomous ship.</summary>
public enum AutonomousCargoWaitReason
{
    Waiting,
    Searching,
    Collecting,
    NoVisibleCargo,
    NoCapacity,
    NoViableCargo,
    BindingDirection,
    Freight,
    Busy,
    ControllerUnavailable,
}

internal sealed record AutonomousCargoShipCheckpoint(
    ShipId Ship,
    int Offset,
    SimulationTime? ContinueAt,
    ShipOrderId? Commitment,
    AutonomousCargoWaitReason Reason,
    ulong SourceRevision = 0);

internal sealed record AutonomousCargoSelectionCheckpoint(
    IReadOnlyList<AutonomousCargoShipCheckpoint?> Ships,
    EventKey? Wake);
