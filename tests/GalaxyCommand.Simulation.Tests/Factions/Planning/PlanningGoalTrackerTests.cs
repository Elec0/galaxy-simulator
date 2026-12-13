using GalaxyCommand.Simulation;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class PlanningGoalTrackerTests
{
    private static readonly PrincipalId Faction = new(1);
    private static readonly SimulationDuration Cadence = new(10);
    private static readonly FreightPlanningTerms Freight = new(new(2), new(1), new(8), new(10));

    [Fact]
    public void CommittedShortfallCreatesOneRoleOwnedRequestAndCreditsExistingWorkByIdentity()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy policy = Policy(PlanningGoalKind.ReserveStock, 1);
        tracker.SetPolicies([policy]);

        InitialPlanningRequest proposed = Assert.Single(tracker.Evaluate(new(0), [Evidence(policy, 4)], []).Requests);
        Assert.Equal(CouncilRole.Logistics, proposed.Role);
        Assert.Equal(new Quantity(6), Assert.IsType<FreightPlanningTerms>(proposed.Terms).Quantity);
        var version = new PlanningRequestVersion(new(1), 1);
        PlanningGoalWorkEvidence credit = new(proposed.Objective, version, new(6));

        Assert.Empty(tracker.Evaluate(new(1), [Evidence(policy, 4)], [credit, credit]).Requests);
        Assert.Empty(tracker.Evaluate(new(2), [Evidence(policy, 4)], [credit]).Requests);
        Assert.Equal(PlanningGoalStatus.Working, Assert.Single(tracker.CaptureGoals()).Status);
    }

    [Fact]
    public void FiniteGoalFinishesOnCommittedAchievementAndLaterEpisodeGetsAnotherId()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy policy = Policy(PlanningGoalKind.PatrolCoverage, 1) with { Standing = false };
        tracker.SetPolicies([policy]);
        InitialPlanningRequest first = Assert.Single(tracker.Evaluate(new(0), [Evidence(policy, 2)], []).Requests);

        PlanningGoalClosure closed = Assert.Single(tracker.Evaluate(new(1), [Evidence(policy, 10)], []).Closed);
        Assert.Equal(first.Objective, closed.Objective);
        Assert.Equal(PlanningGoalStatus.Completed, closed.Reason);

        InitialPlanningRequest later = Assert.Single(tracker.Evaluate(new(2), [Evidence(policy, 0)], []).Requests);
        Assert.Equal(CouncilRole.Military, later.Role);
        Assert.True(later.Objective.Value > first.Objective.Value);
    }

    [Fact]
    public void StandingGoalMonitorsHysteresisAndKeepsItsIdWhenTheNeedReturns()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy policy = Policy(PlanningGoalKind.ReserveStock, 1);
        tracker.SetPolicies([policy]);
        InitialPlanningRequest first = Assert.Single(tracker.Evaluate(new(0), [Evidence(policy, 2)], []).Requests);
        tracker.Evaluate(new(1), [Evidence(policy, 10)], []);

        Assert.Empty(tracker.Evaluate(new(2), [Evidence(policy, 8)], []).Requests);
        Assert.Equal(PlanningGoalStatus.Monitoring, Assert.Single(tracker.CaptureGoals()).Status);

        InitialPlanningRequest resumed = Assert.Single(tracker.Evaluate(new(3), [Evidence(policy, 4)], []).Requests);
        Assert.Equal(first.Objective, resumed.Objective);
    }

    [Fact]
    public void EssentialGoalsLeadTheBoundedWaveAndDeferredWorkSurvivesRestore()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy[] policies = Enumerable.Range(1, 20).Select(value =>
            Policy(PlanningGoalKind.ProductionShortfall, (ulong)value)).ToArray();
        policies[19] = policies[19] with { Tier = CouncilOutcomeTier.EssentialOperation };
        tracker.SetPolicies(policies.Reverse());
        PlanningGoalEvidence[] evidence = policies.Select(policy => Evidence(policy, 0)).ToArray();

        PlanningGoalEvaluation batch = tracker.Evaluate(new(0), evidence.Reverse().ToArray(), []);
        Assert.Equal(16, batch.Requests.Count);
        Assert.Equal(CouncilRole.Industry, batch.Requests[0].Role);
        Assert.Equal(20UL, Assert.IsType<ProductionPlanningTerms>(batch.Requests[0].Terms).Facility.Value);
        Assert.Equal(new SimulationTime(10), tracker.NextEvaluationAt);
        Assert.Empty(tracker.Evaluate(new(0), evidence, []).Requests);

        var restored = PlanningGoalTracker.RestoreCheckpoint(tracker.CaptureCheckpoint()).Value!;
        Assert.Equal(tracker.Evaluate(new(10), evidence, []).Requests.Select(request => (request.Objective, request.Terms)),
            restored.Evaluate(new(10), evidence.Reverse().ToArray(), []).Requests.Select(request => (request.Objective, request.Terms)));
        Assert.Null(restored.NextEvaluationAt);
    }

    [Fact]
    public void ABlockedGoalOnlyWakesOnRelevantChangeAndCoalescesSameTimestampChanges()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy policy = Policy(PlanningGoalKind.ReserveStock, 1);
        tracker.SetPolicies([policy]);

        Assert.Empty(tracker.Evaluate(new(0), [Evidence(policy, 0, PlanningGoalBlocker.InsufficientStock)], []).Requests);
        Assert.Null(tracker.NextEvaluationAt);
        Assert.Empty(tracker.Evaluate(new(0), [Evidence(policy, 0)], []).Requests);
        Assert.Equal(new SimulationTime(10), tracker.NextEvaluationAt);
        Assert.Empty(tracker.Evaluate(new(5), [Evidence(policy, 0)], []).Requests);
        Assert.Single(tracker.Evaluate(new(10), [Evidence(policy, 0)], []).Requests);
    }

    [Fact]
    public void DeadlineClosesOnceAndReconcilesOutstandingRequests()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy policy = Policy(PlanningGoalKind.PatrolCoverage, 1) with { Deadline = new(10) };
        tracker.SetPolicies([policy]);
        InitialPlanningRequest request = Assert.Single(tracker.Evaluate(new(0), [Evidence(policy, 0)], []).Requests);
        Assert.Equal(new SimulationTime(10), tracker.NextEvaluationAt);

        PlanningGoalClosure closure = Assert.Single(tracker.Evaluate(new(10), [], []).Closed);
        Assert.Equal(request.Objective, closure.Objective);
        Assert.Equal(PlanningGoalStatus.DeadlineMissed, closure.Reason);
        Assert.Empty(tracker.Evaluate(new(11), [Evidence(policy, 0)], []).Requests);
        Assert.Null(tracker.NextEvaluationAt);
    }

    [Fact]
    public void SatisfiedStandingGoalRetiresItsHardCutoffWithoutClosingTwice()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy policy = Policy(PlanningGoalKind.ReserveStock, 1) with { Deadline = new(10) };
        tracker.SetPolicies([policy]);
        tracker.Evaluate(new(0), [Evidence(policy, 0)], []);
        Assert.Single(tracker.Evaluate(new(9), [Evidence(policy, 10)], []).Closed);

        Assert.Empty(tracker.Evaluate(new(10), [], []).Closed);
        Assert.Equal(PlanningGoalStatus.Completed, Assert.Single(tracker.CaptureGoals()).Status);
        Assert.Null(tracker.NextEvaluationAt);
    }

    [Fact]
    public void OlderDeferredGoalPrecedesFreshWorkInTheSameTier()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy[] old = Enumerable.Range(1, 17).Select(scope =>
            Policy(PlanningGoalKind.ProductionShortfall, (ulong)scope)).ToArray();
        PlanningGoalPolicy fresh = Policy(PlanningGoalKind.ProductionShortfall, 18) with { Priority = 100 };
        tracker.SetPolicies([.. old, fresh]);
        tracker.Evaluate(new(0), old.Select(policy => Evidence(policy, 0)).ToArray(), []);

        PlanningGoalEvaluation result = tracker.Evaluate(new(10), [Evidence(fresh, 0)], []);

        Assert.Equal([17UL, 18UL], result.Requests.Select(request =>
            Assert.IsType<ProductionPlanningTerms>(request.Terms).Facility.Value));
    }

    [Fact]
    public void LatestCreditedRevisionLimitsAdditionalWorkAndPreservesAuthorizedCutoffs()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy policy = Policy(PlanningGoalKind.ReserveStock, 1) with
        {
            Deadline = new(100),
            Work = Freight with { LatestDelivery = new(80) },
            Alternatives = [Freight with { Quantity = new Quantity(3), LatestDelivery = new(90) }],
        };
        tracker.SetPolicies([policy]);
        InitialPlanningRequest prior = Assert.Single(tracker.Evaluate(new(0), [Evidence(policy, 0)], []).Requests);
        PlanningGoalWorkEvidence[] credit = [
            new(prior.Objective, new(new(1), 1), new Quantity(8)),
            new(prior.Objective, new(new(1), 2), new Quantity(2)),
        ];

        InitialPlanningRequest proposal = Assert.Single(tracker.Evaluate(new(1), [Evidence(policy, 0)], credit).Requests);

        Assert.Equal(new Quantity(8), Assert.IsType<FreightPlanningTerms>(proposal.Terms).Quantity);
        Assert.Equal(new SimulationTime(80), Assert.IsType<FreightPlanningTerms>(proposal.Terms).LatestDelivery);
        var alternate = Assert.IsType<FreightPlanningTerms>(Assert.Single(proposal.Alternatives!));
        Assert.Equal(new Quantity(3), alternate.Quantity);
        Assert.Equal(new SimulationTime(90), alternate.LatestDelivery);
    }

    [Fact]
    public void OwnerEstablishedDeliveryBoundClosesGoalBeforeTheCutoff()
    {
        var tracker = new PlanningGoalTracker();
        PlanningGoalPolicy policy = Policy(PlanningGoalKind.PatrolCoverage, 1) with { Deadline = new(10) };
        tracker.SetPolicies([policy]);
        PlanningGoalEvidence blocked = Evidence(policy, 0, PlanningGoalBlocker.RouteUnavailable);
        Assert.Empty(tracker.Evaluate(new(0), [blocked], []).Closed);

        PlanningGoalEvaluation evaluation = tracker.Evaluate(new(1), [blocked with { EarliestAchievableAt = new(11) }], []);

        Assert.Equal(PlanningGoalStatus.DeadlineMissed, Assert.Single(evaluation.Closed).Reason);
        Assert.Empty(evaluation.Requests);
    }

    private static PlanningGoalPolicy Policy(PlanningGoalKind kind, ulong scope) =>
        new(new(Faction, kind, scope), CouncilOutcomeTier.StandingGoal, 0, new Quantity(5), new Quantity(10),
            kind == PlanningGoalKind.ProductionShortfall
                ? new ProductionPlanningTerms(new FacilityId(scope), new MaterialId(8))
                : Freight,
            Cadence);

    private static PlanningGoalEvidence Evidence(PlanningGoalPolicy policy, ulong achieved,
        PlanningGoalBlocker blocker = PlanningGoalBlocker.None) => new(policy.Key, new(achieved), blocker);
}
