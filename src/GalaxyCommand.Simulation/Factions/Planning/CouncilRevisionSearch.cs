using System.Collections.Immutable;

namespace GalaxyCommand.Simulation.Factions.Planning;

/// <summary>A side-effect-free owner feasibility check on the committed decision view.</summary>
public sealed record CouncilOwnerCheck(string Owner, string Key, Func<bool> IsCompatible);

public sealed record CouncilRevisionCandidate(
    CouncilOption Option,
    ImmutableArray<CouncilOwnerCheck> OwnerChecks);

public sealed record CouncilRevisionFailure(string Owner, string Key);

public sealed record CouncilRejectedRevision(
    string OptionKey,
    ImmutableArray<CouncilRevisionFailure> FailedChecks);

public sealed record CouncilRevisionResult(
    ImmutableArray<CouncilOption> Verified,
    ImmutableArray<CouncilRejectedRevision> Rejected,
    bool BudgetExhausted,
    int SchedulesEvaluated,
    int OwnerChecks);

public static class CouncilRevisionSearch
{
    /// <summary>
    /// Evaluates a canonical candidate prefix against the shared limits. Candidates left by the
    /// limits stay unresolved, and earlier verified options remain usable. The caller must spend
    /// the participating disputes' revision allowance before starting the search.
    /// </summary>
    public static CouncilRevisionResult Evaluate(int candidateCount, Func<int, CouncilRevisionCandidate> candidateAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(candidateCount);
        ArgumentNullException.ThrowIfNull(candidateAt);
        var budget = new CouncilRevisionBudget();
        var verified = ImmutableArray.CreateBuilder<CouncilOption>();
        var rejected = ImmutableArray.CreateBuilder<CouncilRejectedRevision>();

        for (int index = 0; index < candidateCount && index < CouncilRevisionBudget.MaxSchedules; index++)
        {
            CouncilRevisionCandidate item = candidateAt(index);
            ImmutableArray<CouncilOwnerCheck> checks = item.OwnerChecks.IsDefault ? [] : item.OwnerChecks;
            if (!budget.TrySchedule(checks.Length))
                break;

            // Charge a whole candidate before dispatch so no partial owner assessment can become feasible.
            ImmutableArray<CouncilRevisionFailure> failures = checks
                .OrderBy(check => check.Owner, StringComparer.Ordinal)
                .ThenBy(check => check.Key, StringComparer.Ordinal)
                .Where(check => !check.IsCompatible())
                .Select(check => new CouncilRevisionFailure(check.Owner, check.Key))
                .ToImmutableArray();
            if (failures.IsEmpty && item.Option.Feasible && item.Option.SatisfiesOperatingConstraints)
                verified.Add(item.Option);
            else
                rejected.Add(new(item.Option.Key, failures));
        }

        return new(verified.ToImmutable(), rejected.ToImmutable(), budget.Schedules < candidateCount,
            budget.Schedules, budget.OwnerChecks);
    }
}
