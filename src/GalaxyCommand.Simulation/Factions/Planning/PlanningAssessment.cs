namespace GalaxyCommand.Simulation.Factions.Planning;

public enum PlanningAssessmentBlocker
{
    None,
    DestinationCapacity,
    NoEligibleFreighter,
    NoAvailableFreighter,
    InsufficientCargoCapacity,
    InsufficientSourceStock,
    AccessDenied,
    RouteUnavailable,
    DeliveryWindow,
    FacilityUnavailable,
    RecipeUnavailable,
    ProductionDeadlineMissed,
    InsufficientProductionStock,
    OutputStorageUnavailable,
    AdmissionRejected,
    CouncilDeferred,
    ResourceConflict,
    RevisionBudgetExhausted,
}

public enum PlanningDependencyKind
{
    InventoryStock,
    InventoryIntake,
    SupplyOffer,
    Freighter,
    FreighterCargo,
    FreighterPosition,
    EndpointAccess,
    Navigation,
    ProductionFacility,
    ProductionRecipe,
    Commitment,
    CouncilGovernment,
}

/// <summary>
/// Stable identity for one fact in an owner's committed read view. Subject distinguishes
/// scoped facts such as the material in an inventory or the destination of a route.
/// </summary>
public readonly record struct PlanningDependencyKey(PlanningDependencyKind Kind, ulong OwnerKey, ulong SubjectKey = 0);

/// <summary>
/// A canonical owner value, such as a stock quantity, relationship generation, or active job ID.
/// The value excludes observation time unless time itself is the eligibility condition.
/// </summary>
public readonly record struct PlanningDependency(PlanningDependencyKey Key, ulong Value);

/// <summary>One assessed option and the resources it would need for an exact request revision.</summary>
public sealed record PlanningOptionAssessment(PlanningRequestVersion Version, string Key, SimulationTime ReadyAt,
    IReadOnlyList<PlanningClaim> Claims, FactionFreightOption? Freight);

/// <summary>The latest resolved assessment for one exact request revision and its wake evidence.</summary>
public sealed record PlanningAssessment(
    PlanningRequestVersion Version,
    SimulationTime AssessedAt,
    PlanningAssessmentBlocker Blocker,
    IReadOnlyList<PlanningDependency> Dependencies,
    SimulationTime? WakeAt = null,
    IReadOnlyList<PlanningOptionAssessment>? Options = null);

public sealed record PlanningAssessmentCheckpoint(IReadOnlyList<PlanningAssessment> Assessments);
