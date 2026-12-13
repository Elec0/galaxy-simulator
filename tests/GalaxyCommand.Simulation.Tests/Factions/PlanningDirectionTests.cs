using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class PlanningDirectionTests
{
    private static readonly PrincipalId Faction = new(1);
    private static readonly PlanningObjectiveId Objective = new(10);

    [Fact]
    public void PriorityAndConstraintReachOnlyAuthorizedMembersOfTheirGroup()
    {
        var tracker = new PlanningDirectionTracker();
        PlanningDirectionAuthority first = Authority(1);
        PlanningDirectionAuthority second = Authority(2);
        PlanningDirection priority = tracker.Issue(Faction, Objective,
            new PlanningPriorityDirection(PlanningWorkKind.Freight, 12), [second, first]);
        PlanningDirection constraint = tracker.Issue(Faction, Objective,
            new PlanningConstraintDirection(PlanningWorkKind.Mining, PlanningConstraintMode.Prohibit), [second]);

        Assert.Equal([first.Delegation.Ship, second.Delegation.Ship], priority.Scope.Select(binding => binding.Ship).ToArray());
        Assert.Equal(priority, Assert.Single(tracker.CaptureForShip(first, SimulationTime.Zero)).Direction);
        Assert.Equal([priority, constraint], tracker.CaptureForShip(second, SimulationTime.Zero).Select(value => value.Direction).ToArray());
        Assert.Empty(tracker.CaptureForShip(Authority(3), SimulationTime.Zero));
        Assert.Empty(tracker.CaptureForShip(first with { Delegation = first.Delegation with { Faction = new(2) } }, SimulationTime.Zero));
        Assert.Throws<InvalidOperationException>(() =>
            tracker.Issue(Faction, Objective, new PlanningPriorityDirection(PlanningWorkKind.Freight, 3), [Authority(2, scripted: true)]));
    }

    [Fact]
    public void ChangedControllerGenerationMakesTheOldProposalIneligibleAfterResume()
    {
        var tracker = new PlanningDirectionTracker();
        PlanningDirectionAuthority original = Authority(1);
        tracker.Issue(Faction, Objective, Assignment(), [original]);
        PlanningDirectionSelection proposal = Assert.Single(tracker.CaptureForShip(original, SimulationTime.Zero));

        Assert.True(tracker.CanAdmit(proposal, original, SimulationTime.Zero));
        Assert.Empty(tracker.CaptureForShip(Authority(1, 1, scripted: true), SimulationTime.Zero));

        PlanningDirectionAuthority resumed = Authority(1, 2);
        Assert.False(tracker.CanAdmit(proposal, resumed, SimulationTime.Zero));
        PlanningDirectionSelection fresh = Assert.Single(tracker.CaptureForShip(resumed, SimulationTime.Zero));
        Assert.True(tracker.CanAdmit(fresh, resumed, SimulationTime.Zero));
    }

    [Fact]
    public void DirectAssignmentEnforcesTimeWindowAndCurrentWorkReference()
    {
        var tracker = new PlanningDirectionTracker();
        PlanningDirectionAuthority authority = Authority(1);
        var work = new PlanningRequestVersion(new(1), 1);
        tracker.Issue(Faction, Objective, Assignment(new(15)), [authority],
            effectiveFrom: new(5), expiresAt: new(20), work: work);

        Assert.Equal(new SimulationTime(5), tracker.NextBoundary(SimulationTime.Zero));
        Assert.Empty(tracker.CaptureForShip(authority, new(4)));
        PlanningDirectionSelection selection = Assert.Single(tracker.CaptureForShip(authority, new(5)));
        Assert.False(tracker.CanAdmit(selection, authority, new(5)));
        Assert.False(tracker.CanAdmit(selection, authority, new(5), value => value.Id == new PlanningRequestId(2)));
        Assert.True(tracker.CanAdmit(selection, authority, new(5), value => value == work));
        Assert.False(tracker.CanAdmit(selection, authority, new(15), value => value == work));
        Assert.Empty(tracker.CaptureForShip(authority, new(20)));
    }

    [Fact]
    public void AssignmentConflictsAreRejectedBeforeTheyReachTheShip()
    {
        var tracker = new PlanningDirectionTracker();
        PlanningDirectionAuthority first = Authority(1);
        PlanningDirectionAuthority second = Authority(2);
        Assert.Throws<ArgumentException>(() => tracker.Issue(Faction, Objective, Assignment(), [first, second]));

        tracker.Issue(Faction, Objective, Assignment(), [first], effectiveFrom: new(1), expiresAt: new(5));
        Assert.Throws<InvalidOperationException>(() =>
            tracker.Issue(Faction, new(11), Assignment(), [first], effectiveFrom: new(2)));
        PlanningDirection adjacent = tracker.Issue(Faction, new(11), Assignment(), [first], effectiveFrom: new(5));

        Assert.Equal(new PlanningDirectionId(2), adjacent.Version.Id);
        Assert.Equal(adjacent, Assert.Single(tracker.CaptureForShip(first, new(5))).Direction);
    }

    [Fact]
    public void RevisionAndWithdrawalPreserveExactOrderUntilTheOwningDomainReleasesIt()
    {
        var tracker = new PlanningDirectionTracker();
        PlanningDirectionAuthority authority = Authority(1);
        PlanningDirection issued = tracker.Issue(Faction, Objective, Assignment(), [authority]);
        PlanningDirectionSelection selection = Assert.Single(tracker.CaptureForShip(authority, SimulationTime.Zero));
        var order = new PlanningDirectionWorkReference.Order(new(40));

        Assert.True(tracker.RecordAdmission(selection, authority, SimulationTime.Zero, order));
        Assert.False(tracker.RecordAdmission(selection, authority, SimulationTime.Zero, new PlanningDirectionWorkReference.Order(new(41))));
        PlanningDirection revised = tracker.Revise(issued.Version,
            new PlanningAssignmentDirection(new ProductionPlanningTerms(new(1), new(2)), []), [authority]);
        Assert.Equal(issued.Version.Id, revised.Version.Id);
        Assert.Equal(2UL, revised.Version.Revision);
        Assert.False(tracker.CanAdmit(selection, authority, SimulationTime.Zero));
        PlanningDirectionSelection current = Assert.Single(tracker.CaptureForShip(authority, SimulationTime.Zero));
        Assert.False(tracker.CanAdmit(current, authority, SimulationTime.Zero));

        PlanningDirection withdrawn = tracker.Withdraw(revised.Version);
        Assert.True(withdrawn.Withdrawn);
        Assert.Empty(tracker.CaptureForShip(authority, SimulationTime.Zero));
        PlanningDirectionAdmission pending = Assert.Single(tracker.CaptureReleaseRequests());
        Assert.Equal(issued.Version, pending.Version);
        Assert.Equal(order, pending.Reference);
        Assert.False(tracker.CloseAdmission(revised.Version, order));
        Assert.True(tracker.CloseAdmission(issued.Version, order));
        Assert.Empty(tracker.CaptureReleaseRequests());
    }

    [Fact]
    public void SaveRestoreKeepsPendingSafetyReleaseAndDoesNotReplayAdmission()
    {
        var tracker = new PlanningDirectionTracker();
        PlanningDirectionAuthority authority = Authority(1);
        PlanningDirection issued = tracker.Issue(Faction, Objective, Assignment(), [authority], expiresAt: new(8));
        PlanningDirectionSelection selection = Assert.Single(tracker.CaptureForShip(authority, SimulationTime.Zero));
        var transport = new PlanningDirectionWorkReference.Transport(new(60));
        Assert.True(tracker.RecordAdmission(selection, authority, SimulationTime.Zero, transport));
        tracker.ObserveExpiry(new(8));

        PlanningDirectionCheckpoint checkpoint = Assert.IsType<PlanningDirectionCheckpoint>(tracker.CaptureCheckpoint());
        PlanningDirectionTracker restored = Assert.IsType<PlanningDirectionTracker>(PlanningDirectionTracker.RestoreCheckpoint(checkpoint).Value);

        Assert.Empty(restored.CaptureForShip(authority, new(8)));
        PlanningDirectionAdmission pending = Assert.Single(restored.CaptureReleaseRequests());
        Assert.Equal(issued.Version, pending.Version);
        Assert.Equal(transport, pending.Reference);
        PlanningDirection next = restored.Issue(Faction, Objective,
            new PlanningPriorityDirection(PlanningWorkKind.Patrol, 1), [authority]);
        Assert.Equal(new PlanningDirectionId(2), next.Version.Id);
    }

    [Fact]
    public void ReplacementCannotAdmitWhileTheSameShipStillOwesReleasedDirectionWork()
    {
        var tracker = new PlanningDirectionTracker();
        PlanningDirectionAuthority authority = Authority(1);
        PlanningDirection first = tracker.Issue(Faction, Objective, Assignment(), [authority]);
        PlanningDirectionSelection original = Assert.Single(tracker.CaptureForShip(authority, SimulationTime.Zero));
        var old = new PlanningDirectionWorkReference.Transport(new(1));
        Assert.True(tracker.RecordAdmission(original, authority, SimulationTime.Zero, old));
        tracker.Withdraw(first.Version);
        tracker.Issue(Faction, new(11), Assignment(), [authority]);

        PlanningDirectionSelection successor = Assert.Single(tracker.CaptureForShip(authority, SimulationTime.Zero));
        Assert.False(tracker.CanAdmit(successor, authority, SimulationTime.Zero));
        Assert.True(tracker.CloseAdmission(first.Version, old));
        Assert.True(tracker.CanAdmit(successor, authority, SimulationTime.Zero));
    }

    private static PlanningAssignmentDirection Assignment(SimulationTime? reviewBy = null) =>
        new(new FreightPlanningTerms(new(1), new(1), new(1), new Quantity(4)), [], reviewBy);

    private static PlanningDirectionAuthority Authority(ulong ship, ulong revision = 0, bool scripted = false)
    {
        var source = new CommandSourceId($"autonomous-{ship}");
        var baseController = new ActorController(ActorControllerKind.Autonomous, source);
        ActorController active = scripted
            ? new ActorController(ActorControllerKind.Script, new CommandSourceId("script"))
            : baseController;
        return new(new(Faction, new(ship), source),
            new(baseController, active, scripted ? active : null, scripted ? new("override") : null, new(revision)));
    }
}
