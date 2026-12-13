using System.Collections.Immutable;

namespace GalaxyCommand.Simulation.Factions.Planning;

public enum CouncilStyle
{
    Charter,
    ChairLed,
    Majority,
}

public enum CouncilRole
{
    Military,
    Industry,
    Logistics,
}

[Flags]
public enum CouncilRoleAvailability
{
    None = 0,
    Military = 1 << 0,
    Industry = 1 << 1,
    Logistics = 1 << 2,
    MilitaryIndustry = Military | Industry,
    MilitaryLogistics = Military | Logistics,
    IndustryLogistics = Industry | Logistics,
    All = Military | Industry | Logistics,
}

public enum CouncilOutcomeTier
{
    EssentialOperation,
    ExistingCommitment,
    StandingGoal,
}

public enum CouncilDecisionSource
{
    NoFeasibleOption,
    Charter,
    Chair,
    Majority,
    CharterFallback,
}

public enum CouncilCriterion
{
    NoFeasibleOption,
    OnlyFeasibleOption,
    OutcomeCount,
    OutcomeDeadline,
    ProtectedTier,
    PrimaryEffect,
    SupportingEffect,
    Readiness,
    CanonicalKey,
    MajorityVotes,
    UnavailableRole,
}

public sealed record CouncilGovernment(
    CouncilStyle Style = CouncilStyle.Charter,
    CouncilRole? Chair = null,
    CouncilRoleAvailability AvailableRoles = CouncilRoleAvailability.All);

public sealed record CouncilOutcome(string Id, CouncilOutcomeTier Tier, SimulationTime? Deadline = null);

/// <summary>Owner-provided benefit estimates in one objective's authorized units.</summary>
public sealed record CouncilObjectiveEffect(
    string ObjectiveId,
    int Priority,
    CouncilOutcomeTier? ProtectedTier,
    long PrimaryEffect,
    long SupportingEffect,
    SimulationTime? ReadyAt = null);

public sealed record CouncilRoleEffect(CouncilRole Role, ImmutableArray<CouncilObjectiveEffect> Objectives);

/// <summary>Feasibility and operating constraints are checked by the relevant resource and policy owners.</summary>
public sealed record CouncilOption(
    string Key,
    ImmutableArray<CouncilOutcome> Outcomes,
    ImmutableArray<CouncilRoleEffect> RoleEffects = default,
    bool Feasible = true,
    bool SatisfiesOperatingConstraints = true);

public readonly record struct CouncilComparison(
    CouncilCriterion Criterion,
    CouncilOutcomeTier? Tier = null,
    CouncilRole? Role = null,
    string? ObjectiveId = null);

public sealed record CouncilVote(CouncilRole Role, string? OptionKey, CouncilComparison Comparison);

public sealed record CouncilDecision(
    CouncilOption? Selected,
    CouncilDecisionSource Source,
    CouncilComparison Comparison,
    ImmutableArray<CouncilVote> Votes);

/// <summary>Evidence from the first decision boundary and a bounded check that could change its result.</summary>
public sealed record CouncilRevisionOpportunity(
    bool RevisionUsed,
    bool SharedImportance,
    CouncilRoleAvailability MaterialRoles,
    string? TargetedChange,
    SimulationTime EvaluationCompletesAt,
    SimulationTime LatestAdmission);
