using System.Collections.Immutable;
using System.Numerics;

namespace GalaxyCommand.Simulation.Factions.Planning;

public static class CouncilPolicy
{
    private static readonly CouncilOutcomeTier[] Tiers = Enum.GetValues<CouncilOutcomeTier>();
    private static readonly CouncilRole[] Roles = Enum.GetValues<CouncilRole>();

    /// <summary>
    /// Selects only feasible and lawful options at one committed boundary. The decision and each vote
    /// carry their first meaningful comparison for explanations and replay diagnostics.
    /// </summary>
    public static CouncilDecision Decide(CouncilGovernment government, IEnumerable<CouncilOption> options)
    {
        CouncilOption[] feasible = options.Where(option => option.Feasible && option.SatisfiesOperatingConstraints)
            .ToArray();
        if (feasible.Length == 0)
            return new(null, CouncilDecisionSource.NoFeasibleOption, new(CouncilCriterion.NoFeasibleOption), []);

        if (government.Style == CouncilStyle.ChairLed &&
            government.Chair is CouncilRole chair &&
            IsAvailable(government, chair))
        {
            var choice = SelectForRole(feasible, chair);
            return new(choice.Option, CouncilDecisionSource.Chair, choice.Comparison, []);
        }

        ImmutableArray<CouncilVote> votes = [];
        if (government.Style == CouncilStyle.Majority)
        {
            votes = Roles.Select(role => Vote(government, feasible, role)).ToImmutableArray();
            string? winner = votes.Where(vote => vote.OptionKey is not null)
                .GroupBy(vote => vote.OptionKey, StringComparer.Ordinal)
                .SingleOrDefault(group => group.Count() >= 2)?.Key;
            if (winner is not null)
            {
                CouncilOption option = feasible.First(candidate => candidate.Key == winner);
                return new(option, CouncilDecisionSource.Majority, new(CouncilCriterion.MajorityVotes), votes);
            }
        }

        var charter = Select(feasible, CompareCharter);
        var source = government.Style == CouncilStyle.Charter
            ? CouncilDecisionSource.Charter
            : CouncilDecisionSource.CharterFallback;
        return new(charter.Option, source, charter.Comparison, votes);
    }

    /// <summary>
    /// Applies the shared importance floor and any government-specific extension after verifying
    /// that the dispute still has an allowance and the targeted check can conclude by admission.
    /// </summary>
    public static bool ShouldRequestRevision(CouncilGovernment government, CouncilRevisionOpportunity opportunity)
    {
        if (opportunity.RevisionUsed ||
            string.IsNullOrWhiteSpace(opportunity.TargetedChange) ||
            opportunity.EvaluationCompletesAt > opportunity.LatestAdmission)
            return false;

        if (opportunity.SharedImportance)
            return true;

        CouncilRoleAvailability material = opportunity.MaterialRoles & government.AvailableRoles & CouncilRoleAvailability.All;
        return government.Style switch
        {
            CouncilStyle.ChairLed when government.Chair is CouncilRole chair && IsAvailable(government, chair) =>
                material != CouncilRoleAvailability.None,
            CouncilStyle.Majority => BitOperations.PopCount((uint)material) >= 2,
            _ => false,
        };
    }

    /// <summary>Records an abstention when a role is unavailable at this boundary.</summary>
    private static CouncilVote Vote(CouncilGovernment government, CouncilOption[] feasible, CouncilRole role)
    {
        if (!IsAvailable(government, role))
            return new(role, null, new(CouncilCriterion.UnavailableRole, Role: role));

        var choice = SelectForRole(feasible, role);
        return new(role, choice.Option.Key, choice.Comparison);
    }

    private static bool IsAvailable(CouncilGovernment government, CouncilRole role) =>
        (((CouncilRoleAvailability)(1 << (int)role)) & government.AvailableRoles) != CouncilRoleAvailability.None;

    /// <summary>Sorts objective identities once per role, keeping comparisons in each objective's own units.</summary>
    private static (CouncilOption Option, CouncilComparison Comparison) SelectForRole(CouncilOption[] options, CouncilRole role)
    {
        string[] objectives = options.SelectMany(option => GetEffects(option, role))
            .GroupBy(effect => effect.ObjectiveId, StringComparer.Ordinal)
            .OrderByDescending(group => group.Max(effect => effect.Priority))
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group.Key)
            .ToArray();
        return Select(options, (left, right) => CompareRole(left, right, role, objectives));
    }

    /// <summary>Finds the winner and the comparison to the next distinct canonical option.</summary>
    private static (CouncilOption Option, CouncilComparison Comparison) Select(
        CouncilOption[] options,
        Func<CouncilOption, CouncilOption, (int Order, CouncilComparison Comparison)> compare)
    {
        CouncilOption[] ordered = options.OrderBy(option => option,
                Comparer<CouncilOption>.Create((left, right) => compare(left, right).Order))
            .DistinctBy(option => option.Key, StringComparer.Ordinal)
            .Take(2)
            .ToArray();
        CouncilComparison comparison = ordered.Length == 1
            ? new(CouncilCriterion.OnlyFeasibleOption)
            : compare(ordered[0], ordered[1]).Comparison;
        return (ordered[0], comparison);
    }

    /// <summary>Compares cumulative benefits within each precedence level before moving to the next one.</summary>
    private static (int Order, CouncilComparison Comparison) CompareCharter(CouncilOption left, CouncilOption right)
    {
        foreach (CouncilOutcomeTier tier in Tiers)
        {
            CouncilOutcome[] leftOutcomes = GetOutcomes(left, tier);
            CouncilOutcome[] rightOutcomes = GetOutcomes(right, tier);
            int byCount = rightOutcomes.Length.CompareTo(leftOutcomes.Length);
            if (byCount != 0)
                return (byCount, new(CouncilCriterion.OutcomeCount, tier));

            int byDeadline = CompareTime(
                leftOutcomes.Min(outcome => outcome.Deadline), rightOutcomes.Min(outcome => outcome.Deadline));
            if (byDeadline != 0)
                return (byDeadline, new(CouncilCriterion.OutcomeDeadline, tier));
        }

        return (StringComparer.Ordinal.Compare(left.Key, right.Key), new(CouncilCriterion.CanonicalKey));
    }

    private static CouncilOutcome[] GetOutcomes(CouncilOption option, CouncilOutcomeTier tier) =>
        option.Outcomes.IsDefault
            ? []
            : option.Outcomes.Where(outcome => outcome.Tier == tier)
                .OrderBy(outcome => outcome.Deadline is null)
                .ThenBy(outcome => outcome.Deadline)
                .DistinctBy(outcome => outcome.Id, StringComparer.Ordinal)
                .ToArray();

    /// <summary>
    /// Compares an option against the same prioritized objectives as its rival.
    /// An omitted estimate contributes zero benefit to that objective.
    /// </summary>
    private static (int Order, CouncilComparison Comparison) CompareRole(
        CouncilOption left,
        CouncilOption right,
        CouncilRole role,
        string[] objectives)
    {
        ImmutableArray<CouncilObjectiveEffect> leftEffects = GetEffects(left, role);
        ImmutableArray<CouncilObjectiveEffect> rightEffects = GetEffects(right, role);
        int protectedTier = CompareTier(
            leftEffects.Min(effect => effect.ProtectedTier), rightEffects.Min(effect => effect.ProtectedTier));
        if (protectedTier != 0)
            return (protectedTier, new(CouncilCriterion.ProtectedTier, Role: role));

        foreach (string objective in objectives)
        {
            CouncilObjectiveEffect? a = leftEffects.FirstOrDefault(effect => effect.ObjectiveId == objective);
            CouncilObjectiveEffect? b = rightEffects.FirstOrDefault(effect => effect.ObjectiveId == objective);
            int primary = (b?.PrimaryEffect ?? 0).CompareTo(a?.PrimaryEffect ?? 0);
            if (primary != 0)
                return (primary, new(CouncilCriterion.PrimaryEffect, Role: role, ObjectiveId: objective));
            int supporting = (b?.SupportingEffect ?? 0).CompareTo(a?.SupportingEffect ?? 0);
            if (supporting != 0)
                return (supporting, new(CouncilCriterion.SupportingEffect, Role: role, ObjectiveId: objective));
            int readiness = CompareTime(a?.ReadyAt, b?.ReadyAt);
            if (readiness != 0)
                return (readiness, new(CouncilCriterion.Readiness, Role: role, ObjectiveId: objective));
        }

        return CompareCharter(left, right);
    }

    /// <summary>Combines role contributions for options that supply several work steps.</summary>
    private static ImmutableArray<CouncilObjectiveEffect> GetEffects(CouncilOption option, CouncilRole role)
    {
        if (option.RoleEffects.IsDefault)
            return [];

        return option.RoleEffects.Where(effect => effect.Role == role && !effect.Objectives.IsDefaultOrEmpty)
            .SelectMany(effect => effect.Objectives)
            .ToImmutableArray();
    }

    private static int CompareTime(SimulationTime? left, SimulationTime? right) =>
        Nullable.Compare(left, right) * (left is null || right is null ? -1 : 1);

    private static int CompareTier(CouncilOutcomeTier? left, CouncilOutcomeTier? right) =>
        Nullable.Compare(left, right) * (left is null || right is null ? -1 : 1);
}

/// <summary>
/// Shared dispatch limits for one revision round. The coordinator charges work in canonical
/// candidate order before evaluation.
/// </summary>
public sealed class CouncilRevisionBudget
{
    public const int MaxSchedules = 64;
    public const int MaxOwnerChecks = 256;

    public int Schedules { get; private set; }
    public int OwnerChecks { get; private set; }

    /// <summary>
    /// Charges a complete candidate before any owner checks are dispatched. A failed charge
    /// leaves the allowance unchanged and the candidate unresolved.
    /// </summary>
    public bool TrySchedule(int ownerChecks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ownerChecks);
        if (Schedules == MaxSchedules || ownerChecks > MaxOwnerChecks - OwnerChecks)
            return false;

        Schedules++;
        OwnerChecks += ownerChecks;
        return true;
    }
}
