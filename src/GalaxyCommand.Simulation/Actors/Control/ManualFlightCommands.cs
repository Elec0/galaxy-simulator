namespace GalaxyCommand.Simulation;

public sealed record TakeManualFlightControlCommand(ShipId ShipId) : GameplayCommand("take-manual-flight-control");

public sealed record ReleaseManualFlightControlCommand(ShipId ShipId) : GameplayCommand("release-manual-flight-control");

public sealed record SetManualFlightModeCommand(ShipId ShipId, ManualFlightMode Mode) : GameplayCommand("set-manual-flight-mode");

/// <summary>Arms or cancels cruise, or begins a dropout when the selected ship is cruising.</summary>
public sealed record ToggleManualCruiseCommand(ShipId ShipId) : GameplayCommand("toggle-manual-cruise");

public sealed record SetManualFlightInputCommand(ShipId ShipId, int InputBits) : GameplayCommand("set-manual-flight-input")
{
    public SetManualFlightInputCommand(ShipId shipId, ManualFlightInput input) : this(shipId, (int)input) { }

    public ManualFlightInput Input => (ManualFlightInput)InputBits;
}

/// <summary>Current player-controlled ship and its signed velocity target in throttle mode.</summary>
public sealed record ManualFlightSnapshot(ShipId ShipId, ManualFlightMode Mode, long? TargetVelocityMillimetersPerSecond)
{
    public ManualCruiseState CruiseState { get; init; }
    public SimulationDuration? CruiseElapsed { get; init; }
}

/// <summary>Current phase of the player-controlled cruise drive.</summary>
public enum ManualCruiseState
{
    Off,
    Armed,
    Cruising,
    Dropout,
}

/// <summary>Why the controlled ship was lost and where it last had a local position.</summary>
public sealed record ManualFlightLoss(ShipId ShipId, SystemPosition LastPosition, string Reason);

/// <summary>A numeric system boundary stopped the ship at this position and timestamp while manual control continued.</summary>
public sealed record ManualFlightBoundaryStop(ShipId ShipId, SystemPosition Position, SimulationTime Time);
