using System.Collections.ObjectModel;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

internal sealed record GameSessionRuntimeCheckpoint(
    SimulationEngineCheckpoint<GameEvent> Engine,
    RuntimePolicyManifestCheckpoint RuntimePolicies,
    WorldTopologyCheckpoint WorldTopology,
    SpatialMovementCheckpoint Movement,
    ActorControlRegistryCheckpoint Control,
    ShipOrderCoordinatorCheckpoint Orders,
    EntityLifecycleCheckpoint Lifecycle,
    RelationshipCheckpoint Relationships,
    SessionEconomyCheckpoint? Economy,
    InventoryCommitOwnerCheckpoint? InventoryCommit = null,
    CargoDispositionOwnerCheckpoint? Cargo = null,
    CargoCollectionAttemptOwnerCheckpoint? CargoCollectionAttempts = null,
    IReadOnlyList<CargoCollectionTarget>? CargoCollectionTargets = null,
    StationRuntimeCheckpoint? Stations = null,
    StationTargetContinuationCheckpoint? StationTargetContinuation = null,
    AutonomousCargoSelectionCheckpoint? AutonomousCargoSelection = null);

internal sealed record GameSessionCheckpoint(
    SimulationEngineCheckpoint<GameEvent> Engine,
    RuntimePolicyManifestCheckpoint RuntimePolicies,
    WorldTopologyCheckpoint WorldTopology,
    SpatialMovementCheckpoint Movement,
    ActorControlRegistryCheckpoint Control,
    ShipOrderCoordinatorCheckpoint Orders,
    EntityLifecycleCheckpoint Lifecycle,
    RelationshipCheckpoint Relationships,
    SessionEconomyCheckpoint? Economy,
    DeterministicRandomCheckpoint? Random,
    GameFactStoreCheckpoint Facts,
    CommandAdmissionCheckpoint CommandAdmission,
    InventoryCommitOwnerCheckpoint? InventoryCommit = null,
    SpatialInteractionRegistrationCheckpoint? SpatialInteractions = null,
    PlayerObservationCheckpoint? PlayerObservation = null,
    CargoDispositionOwnerCheckpoint? Cargo = null,
    CargoCollectionAttemptOwnerCheckpoint? CargoCollectionAttempts = null,
    IReadOnlyList<CargoCollectionTarget>? CargoCollectionTargets = null,
    StationRuntimeCheckpoint? Stations = null,
    StationTargetContinuationCheckpoint? StationTargetContinuation = null,
    DialogueOwnerCheckpoint? Dialogue = null)
{
    // Composition provenance accompanies the in-memory checkpoint. The save codec
    // writes its bounded compatibility inventory and identity bindings explicitly.
    internal AuthoredSaveContent? AuthoredContent { get; init; }

    internal AutonomousCargoSelectionCheckpoint? AutonomousCargoSelection { get; init; }

    internal ManualFlightCheckpoint? ManualFlight { get; init; }
}

internal sealed record ManualFlightCheckpoint(ShipId ShipId, ManualFlightMode Mode, long? TargetVelocityMillimetersPerSecond, bool FullStop)
{
    internal ManualCruiseCheckpoint? Cruise { get; init; }
}

internal sealed record ManualCruiseCheckpoint(ManualCruiseState State, SimulationTime? StartedAt);

