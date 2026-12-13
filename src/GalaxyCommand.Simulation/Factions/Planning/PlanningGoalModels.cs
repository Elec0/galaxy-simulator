namespace GalaxyCommand.Simulation.Factions.Planning;

public enum PlanningGoalKind
{
    PatrolCoverage,
    ProductionShortfall,
    ReserveStock,
}

/// <summary>Role-specific observation identity for one faction and authored scope.</summary>
public readonly record struct PlanningGoalKey(PrincipalId Faction, PlanningGoalKind Kind, ulong Scope);

/// <summary>Authored trigger, desired measure, and ordinary work a planner may request for a goal.</summary>
public sealed record PlanningGoalPolicy(
    PlanningGoalKey Key,
    CouncilOutcomeTier Tier,
    int Priority,
    Quantity TriggerBelow,
    Quantity Target,
    PlanningTerms Work,
    SimulationDuration RetryCadence,
    bool Standing = true,
    SimulationTime? Deadline = null,
    IReadOnlyList<PlanningTerms>? Alternatives = null);

public enum PlanningGoalBlocker
{
    None,
    MissingAccess,
    InsufficientStock,
    CapacityUnavailable,
    RouteUnavailable,
}

public enum PlanningGoalStatus
{
    Pending,
    Waiting,
    Working,
    Monitoring,
    Completed,
    DeadlineMissed,
    Withdrawn,
}

/// <summary>Committed observation of the achieved measure and any owner-established delivery bound.</summary>
public sealed record PlanningGoalEvidence(
    PlanningGoalKey Key,
    Quantity Achieved,
    PlanningGoalBlocker Blocker = PlanningGoalBlocker.None,
    SimulationTime? EarliestAchievableAt = null);

/// <summary>Current or admitted work that still meets the goal's authorized outcome.</summary>
public sealed record PlanningGoalWorkEvidence(
    PlanningObjectiveId Objective,
    PlanningRequestVersion Request,
    Quantity Credited);

public sealed record PlanningGoalSnapshot(
    PlanningObjectiveId Objective,
    PlanningGoalKey Key,
    PlanningGoalStatus Status,
    PlanningGoalBlocker Blocker,
    Quantity Remaining,
    SimulationTime? LastEvaluatedAt);

public sealed record PlanningGoalClosure(PlanningObjectiveId Objective, PlanningGoalStatus Reason);

public sealed record PlanningGoalEvaluation(
    IReadOnlyList<InitialPlanningRequest> Requests,
    IReadOnlyList<PlanningGoalClosure> Closed);

internal sealed record PlanningGoalPolicyState(
    PlanningGoalPolicy Policy,
    PlanningGoalSnapshot? Goal,
    PlanningGoalEvidence? Evidence,
    Quantity Credited,
    bool Triggered,
    bool Dirty,
    SimulationTime? NotBefore,
    SimulationTime? QueuedAt);

internal sealed record PlanningGoalCheckpoint(
    ulong LastObjectiveId,
    IReadOnlyList<PlanningGoalPolicyState> Policies,
    IReadOnlyList<PlanningGoalClosure> PendingClosures);
