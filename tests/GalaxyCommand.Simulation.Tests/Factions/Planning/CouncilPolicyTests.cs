using System.Collections.Immutable;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class CouncilPolicyTests
{
    [Fact]
    public void CharterProtectsEssentialOperationsBeforeCommitmentsAndGoals()
    {
        var patrol = new CouncilOption("patrol", [new("patrol", CouncilOutcomeTier.EssentialOperation, At(4))]);
        var shipyard = new CouncilOption(
            "shipyard",
            [new("build-1", CouncilOutcomeTier.ExistingCommitment), new("build-2", CouncilOutcomeTier.ExistingCommitment)]);
        var depot = new CouncilOption("depot", [new("reserve", CouncilOutcomeTier.StandingGoal)]);

        CouncilDecision result = CouncilPolicy.Decide(new(), [depot, shipyard, patrol]);

        Assert.Equal("patrol", result.Selected?.Key);
        Assert.Equal(CouncilCriterion.OutcomeCount, result.Comparison.Criterion);
        Assert.Equal(CouncilOutcomeTier.EssentialOperation, result.Comparison.Tier);
    }

    [Fact]
    public void CharterCountsDistinctOutcomesThenUsesEarlierDeadlineAndCanonicalIdentity()
    {
        var late = new CouncilOption(
            "alpha",
            [new("build-1", CouncilOutcomeTier.ExistingCommitment, At(6)), new("build-1", CouncilOutcomeTier.ExistingCommitment, At(6))]);
        var early = new CouncilOption("beta", [new("build-2", CouncilOutcomeTier.ExistingCommitment, At(5))]);
        var tied = early with { Key = "gamma" };

        Assert.Equal("beta", CouncilPolicy.Decide(new(), [tied, late, early]).Selected?.Key);
        Assert.Equal("beta", CouncilPolicy.Decide(new(), [early, late, tied]).Selected?.Key);
        Assert.Equal(CouncilCriterion.OutcomeDeadline, CouncilPolicy.Decide(new(), [early, late]).Comparison.Criterion);
        Assert.Equal(CouncilCriterion.CanonicalKey, CouncilPolicy.Decide(new(), [early, tied]).Comparison.Criterion);
    }

    [Fact]
    public void ChairCanFavorOwnOutcomeAndUnavailableChairUsesCharter()
    {
        CouncilOption yard = Yard();
        CouncilOption patrol = Patrol();
        var government = new CouncilGovernment(CouncilStyle.ChairLed, CouncilRole.Military);

        Assert.Equal("patrol", CouncilPolicy.Decide(government, [yard, patrol]).Selected?.Key);
        CouncilDecision fallback = CouncilPolicy.Decide(government with { AvailableRoles = CouncilRoleAvailability.Industry }, [patrol, yard]);
        Assert.Equal("yard", fallback.Selected?.Key);
        Assert.Equal(CouncilDecisionSource.CharterFallback, fallback.Source);
    }

    [Fact]
    public void MajorityRequiresTwoMatchingVotesAndFiltersUnauthorizedChoicesFirst()
    {
        CouncilOption yard = Yard();
        CouncilOption patrol = Patrol() with
        {
            RoleEffects = [Effect(CouncilRole.Military, "coverage"), Effect(CouncilRole.Logistics, "stock")],
        };
        var unlawful = new CouncilOption("unlawful", [new("defense", CouncilOutcomeTier.EssentialOperation)],
            SatisfiesOperatingConstraints: false);
        var government = new CouncilGovernment(CouncilStyle.Majority);

        Assert.Equal("patrol", CouncilPolicy.Decide(government, [yard, unlawful, patrol]).Selected?.Key);
        CouncilDecision fallback = CouncilPolicy.Decide(
            government with { AvailableRoles = CouncilRoleAvailability.Military | CouncilRoleAvailability.Industry },
            [patrol, unlawful, yard]);
        Assert.Equal("yard", fallback.Selected?.Key);
        Assert.Equal(CouncilDecisionSource.CharterFallback, fallback.Source);
        Assert.Contains(fallback.Votes, vote => vote.Role == CouncilRole.Logistics && vote.OptionKey is null);
    }

    [Fact]
    public void RoleComparesObjectiveEffectsInPriorityOrderWithoutCombiningUnits()
    {
        var betterOnPriority = new CouncilOption("priority", [],
            [new(CouncilRole.Military, [new("coverage", 10, null, 1, 0), new("ships", 5, null, 0, 0)])]);
        var betterOnLower = new CouncilOption("lower", [],
            [new(CouncilRole.Military, [new("coverage", 10, null, 0, 0), new("ships", 5, null, 1_000, 0)])]);

        CouncilDecision result = CouncilPolicy.Decide(
            new(CouncilStyle.ChairLed, CouncilRole.Military), [betterOnLower, betterOnPriority]);

        Assert.Equal("priority", result.Selected?.Key);
        Assert.Equal("coverage", result.Comparison.ObjectiveId);
    }

    [Fact]
    public void RevisionRequiresNamedChangeMaterialImpactAndTime()
    {
        var opportunity = new CouncilRevisionOpportunity(
            false, false, CouncilRoleAvailability.Industry, "Substitute recipe", At(5), At(6));
        var charter = new CouncilGovernment();
        var majority = new CouncilGovernment(CouncilStyle.Majority);
        var chair = new CouncilGovernment(CouncilStyle.ChairLed, CouncilRole.Industry);

        Assert.False(CouncilPolicy.ShouldRequestRevision(charter, opportunity));
        Assert.True(CouncilPolicy.ShouldRequestRevision(chair, opportunity));
        Assert.False(CouncilPolicy.ShouldRequestRevision(majority, opportunity));
        Assert.True(CouncilPolicy.ShouldRequestRevision(majority,
            opportunity with { MaterialRoles = CouncilRoleAvailability.Industry | CouncilRoleAvailability.Military }));
        Assert.True(CouncilPolicy.ShouldRequestRevision(charter, opportunity with { SharedImportance = true }));
        Assert.False(CouncilPolicy.ShouldRequestRevision(chair, opportunity with { RevisionUsed = true }));
        Assert.False(CouncilPolicy.ShouldRequestRevision(chair, opportunity with { LatestAdmission = At(4) }));
        Assert.False(CouncilPolicy.ShouldRequestRevision(chair, opportunity with { TargetedChange = null }));
    }

    [Fact]
    public void RevisionLimitsChargeOnlyAWholeScheduledCandidate()
    {
        var budget = new CouncilRevisionBudget();
        for (int i = 0; i < CouncilRevisionBudget.MaxSchedules - 1; i++)
            Assert.True(budget.TrySchedule(4));

        Assert.False(budget.TrySchedule(5));
        Assert.True(budget.TrySchedule(4));
        Assert.False(budget.TrySchedule(0));
        Assert.Equal(CouncilRevisionBudget.MaxSchedules, budget.Schedules);
        Assert.Equal(CouncilRevisionBudget.MaxOwnerChecks, budget.OwnerChecks);
    }

    [Fact]
    public void RevisionChecksOwnersInCanonicalOrderAndRetainsEarlyFeasibleOptionsWhenCapped()
    {
        var evaluated = new List<string>();
        CouncilRevisionResult result = CouncilRevisionSearch.Evaluate(65, index =>
            new(new CouncilOption($"schedule-{index}", []),
                [new("transport", "timing", () => Check($"{index}:transport", index != 1)),
                 new("inventory", "stock", () => Check($"{index}:inventory", true))]));

        Assert.True(result.BudgetExhausted);
        Assert.Equal(64, result.SchedulesEvaluated);
        Assert.Equal(128, result.OwnerChecks);
        Assert.Equal("schedule-0", result.Verified[0].Key);
        Assert.Equal("schedule-63", result.Verified[^1].Key);
        Assert.Equal("schedule-1", Assert.Single(result.Rejected).OptionKey);
        Assert.Equal<string>(["0:inventory", "0:transport", "1:inventory", "1:transport"], evaluated.Take(4));
        Assert.DoesNotContain(evaluated, item => item.StartsWith("64:", StringComparison.Ordinal));

        bool Check(string key, bool eligible)
        {
            evaluated.Add(key);
            return eligible;
        }
    }

    [Fact]
    public void RevisionDoesNotExecutePartOfACandidateBeyondOwnerCheckBudget()
    {
        bool dispatchedBeyondBudget = false;
        CouncilRevisionResult result = CouncilRevisionSearch.Evaluate(2, index =>
            index == 0
                ? new(new CouncilOption("fits", []), Enumerable.Range(0, 255)
                    .Select(i => new CouncilOwnerCheck("inventory", $"{i:D3}", () => true)).ToImmutableArray())
                : new(new CouncilOption("too-many-checks", []),
                    [new("inventory", "stock", RejectDispatch), new("transport", "timing", RejectDispatch)]));

        Assert.True(result.BudgetExhausted);
        Assert.Equal(255, result.OwnerChecks);
        Assert.Single(result.Verified);
        Assert.False(dispatchedBeyondBudget);

        bool RejectDispatch()
        {
            dispatchedBeyondBudget = true;
            return false;
        }
    }

    private static CouncilOption Yard() =>
        new("yard", [new("build", CouncilOutcomeTier.ExistingCommitment)], [Effect(CouncilRole.Industry, "build")]);

    private static CouncilOption Patrol() =>
        new("patrol", [new("patrol", CouncilOutcomeTier.StandingGoal)], [Effect(CouncilRole.Military, "coverage")]);

    private static CouncilRoleEffect Effect(CouncilRole role, string objective) =>
        new(role, [new(objective, 1, null, 1, 0)]);

    private static SimulationTime At(ulong milliseconds) => new(milliseconds);
}
