namespace GalaxyCommand.Simulation.Factions.Planning;

public readonly record struct PlanningObjectiveId(ulong Value);
public readonly record struct PlanningRequestId(ulong Value);
public readonly record struct PlanningRequestVersion(PlanningRequestId Id, ulong Revision);

public enum PlanningRequestDisposition
{
    Pending,
    Blocked,
    Deferred,
    Admitted,
    Satisfied,
    Unfulfilled,
    ReviewDue,
    Withdrawn,
    Superseded,
}

public enum PlanningConsequence
{
    Routine,
    MaterialToRole,
    IrreversibleCommitment,
    MajorMilestone,
}

public abstract record PlanningTerms;

public sealed record FreightPlanningTerms(
    InventoryId DestinationInventory,
    LocationId Destination,
    MaterialId Material,
    Quantity Quantity,
    SimulationTime? LatestDelivery = null,
    InventoryId? SourceInventory = null) : PlanningTerms;

public sealed record ProductionPlanningTerms(
    FacilityId Facility,
    MaterialId Output,
    SimulationTime? LatestCompletion = null,
    Quantity? MinimumQuantity = null) : PlanningTerms;

public sealed record PlanningRequest(
    PlanningRequestVersion Version,
    PrincipalId Faction,
    CouncilRole Role,
    PlanningObjectiveId Objective,
    PlanningTerms Terms,
    SimulationTime? ReviewBy,
    PlanningRequestId? Predecessor,
    PlanningRequestDisposition Disposition,
    IReadOnlyList<CouncilOutcome> Outcomes,
    IReadOnlyList<PlanningTerms> Alternatives,
    PlanningConsequence Consequence);

/// <summary>Authored input for a faction planner's initial outstanding need.</summary>
public sealed record InitialPlanningRequest(
    PrincipalId Faction,
    CouncilRole Role,
    PlanningObjectiveId Objective,
    PlanningTerms Terms,
    SimulationTime? ReviewBy = null,
    IReadOnlyList<CouncilOutcome>? Outcomes = null,
    IReadOnlyList<PlanningTerms>? Alternatives = null,
    PlanningConsequence Consequence = PlanningConsequence.Routine);

/// <summary>Explicit planning authority to use a ship under a specific autonomous controller.</summary>
public sealed record FactionPlanningDelegation(PrincipalId Faction, ShipId Ship, CommandSourceId Controller);

/// <summary>Authored government policy at the faction's committed decision boundary.</summary>
public sealed record FactionGovernmentSetup(PrincipalId Faction, CouncilGovernment Government);

internal sealed record PlanningTransportAdmission(PlanningRequestVersion Version, TransportJobId Job,
    PlanningDirectionVersion? Direction = null, FactionFreightOption? Forecast = null);

internal sealed record PlanningProductionAdmission(PlanningRequestVersion Version, FacilityId Facility, ProductionJobId Job);

internal sealed record ScheduledPlanningFreight(PlanningRequestVersion Version, FactionFreightOption Option,
    TransportJobId AfterJob);

internal sealed record PlanningEmergencyRelease(PlanningRequestVersion Need, TransportJobId Job,
    SimulationTime ApprovedAt, EventGeneration? LastRejectedGeneration = null);

/// <summary>One trusted planner mutation against an exact currently owned revision.</summary>
internal abstract record PlanningRequestChange(PlanningRequestVersion Version)
{
    internal sealed record Renew(PlanningRequestVersion Version, SimulationTime ReviewBy) : PlanningRequestChange(Version);

    internal sealed record Revise(PlanningRequestVersion Version, PlanningTerms Terms,
        IReadOnlyList<PlanningTerms>? Alternatives = null, IReadOnlyList<CouncilOutcome>? Outcomes = null,
        PlanningConsequence? Consequence = null) : PlanningRequestChange(Version);

    internal sealed record Replace(PlanningRequestVersion Version, PlanningObjectiveId Objective, PlanningTerms Terms,
        SimulationTime? ReviewBy = null, IReadOnlyList<PlanningTerms>? Alternatives = null,
        IReadOnlyList<CouncilOutcome>? Outcomes = null, PlanningConsequence Consequence = PlanningConsequence.Routine)
        : PlanningRequestChange(Version);

    internal sealed record Withdraw(PlanningRequestVersion Version) : PlanningRequestChange(Version);
}
