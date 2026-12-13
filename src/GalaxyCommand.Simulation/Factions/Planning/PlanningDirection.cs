namespace GalaxyCommand.Simulation.Factions.Planning;

public readonly record struct PlanningDirectionId(ulong Value);
public readonly record struct PlanningDirectionVersion(PlanningDirectionId Id, ulong Revision);

public enum PlanningWorkKind
{
    Freight,
    Production,
    Construction,
    Patrol,
    Reconnaissance,
    Repair,
    Mining,
}

public enum PlanningConstraintMode
{
    Require,
    Prohibit,
}

public abstract record PlanningDirectionTerms;

public sealed record PlanningPriorityDirection(PlanningWorkKind Work, int Weight, LocationId? Location = null)
    : PlanningDirectionTerms;

public sealed record PlanningConstraintDirection(PlanningWorkKind Work, PlanningConstraintMode Mode, LocationId? Location = null)
    : PlanningDirectionTerms;

public sealed record PlanningAssignmentDirection(
    PlanningTerms Terms,
    IReadOnlyList<PlanningTerms> Alternatives,
    SimulationTime? ReviewBy = null) : PlanningDirectionTerms;

public sealed record PlanningDirectionBinding(ShipId Ship, CommandSourceId Controller);

/// <summary>Trusted new-game direction whose recipients still require live autonomous delegation.</summary>
public sealed record InitialPlanningDirection(
    PrincipalId Faction,
    PlanningObjectiveId Objective,
    PlanningDirectionTerms Terms,
    IReadOnlyList<ShipId> Recipients,
    SimulationTime? EffectiveFrom = null,
    SimulationTime? ExpiresAt = null);

/// <summary>Committed direction issued to an explicit autonomous scope and linked to its objective.</summary>
public sealed record PlanningDirection(
    PlanningDirectionVersion Version,
    PrincipalId Faction,
    PlanningObjectiveId Objective,
    PlanningDirectionTerms Terms,
    IReadOnlyList<PlanningDirectionBinding> Scope,
    SimulationTime? EffectiveFrom,
    SimulationTime? ExpiresAt,
    PlanningRequestVersion? Work,
    bool Withdrawn);

/// <summary>Direction captured under the active actor authority for a single ship decision.</summary>
public sealed record PlanningDirectionSelection(
    PlanningDirection Direction,
    ShipId Ship,
    ActorControlRevision ControlRevision);

internal sealed record PlanningDirectionAuthority(FactionPlanningDelegation Delegation, ActorControlSnapshot Control);

public abstract record PlanningDirectionWorkReference
{
    public sealed record Order(ShipOrderId Id) : PlanningDirectionWorkReference;

    public sealed record Transport(TransportJobId Id) : PlanningDirectionWorkReference;
}

public sealed record PlanningDirectionAdmission(
    PlanningDirectionVersion Version,
    ShipId Ship,
    PlanningDirectionWorkReference Reference,
    bool ReleaseRequested);
