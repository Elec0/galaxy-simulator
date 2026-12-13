using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class PlanningAssessmentTests
{
    private static readonly PlanningRequestVersion First = new(new(1), 1);
    private static readonly PlanningDependency Stock = new(new(PlanningDependencyKind.InventoryStock, 2, 4), 3);
    private static readonly PlanningDependency Intake = new(new(PlanningDependencyKind.InventoryIntake, 5), 7);

    [Fact]
    public void UnchangedDependenciesDoNotPollAndChangesCoalesceWithTheCommittedTimestamp()
    {
        var tracker = new PlanningAssessmentTracker();
        Assert.True(tracker.CanAssess(First, At(4), [Stock, Intake]));
        Assert.True(tracker.Record(new(First, At(4), PlanningAssessmentBlocker.InsufficientSourceStock, [Intake, Stock])));

        var replenished = Stock with { Value = 5 };
        Assert.False(tracker.CanAssess(First, At(4), [replenished, Intake]));
        Assert.False(tracker.CanAssess(First, At(5), [Stock, Intake]));
        Assert.True(tracker.CanAssess(First, At(5), [replenished, Intake]));
        Assert.True(tracker.CanAssess(First, At(5), [Stock]));
        Assert.True(tracker.CanAssess(First, At(5), [Stock, Intake, new(new(PlanningDependencyKind.Freighter, 9), 1)]));
        Assert.False(tracker.Record(new(First, At(4), PlanningAssessmentBlocker.CouncilDeferred, [])));
        Assert.Equal(PlanningAssessmentBlocker.InsufficientSourceStock, tracker.Find(First)?.Blocker);
    }

    [Fact]
    public void ANewRevisionCannotBeSuppressedByEarlierAssessmentEvidence()
    {
        var tracker = new PlanningAssessmentTracker();
        var revised = First with { Revision = 2 };
        tracker.Record(new(First, At(4), PlanningAssessmentBlocker.RouteUnavailable, [Stock]));

        Assert.True(tracker.CanAssess(revised, At(4), [Stock]));
        Assert.True(tracker.Record(new(revised, At(4), PlanningAssessmentBlocker.AdmissionRejected, [Stock])));
        Assert.Equal(PlanningAssessmentBlocker.RouteUnavailable, tracker.Find(First)?.Blocker);
        Assert.Equal(PlanningAssessmentBlocker.AdmissionRejected, tracker.Find(revised)?.Blocker);
        Assert.False(tracker.CanAssess(First, At(5), []));
        Assert.False(tracker.Record(new(First, At(5), PlanningAssessmentBlocker.None, [])));
        Assert.False(tracker.CanAssess(revised, At(5), [Stock]));
    }

    [Fact]
    public void ACheckpointRetainsTheScheduledWakeAndCanonicalDependencies()
    {
        var tracker = new PlanningAssessmentTracker();
        var other = new PlanningRequestVersion(new(2), 1);
        tracker.Record(new(other, At(1), PlanningAssessmentBlocker.AccessDenied, []));
        tracker.Record(new(First, At(4), PlanningAssessmentBlocker.NoAvailableFreighter, [Intake, Stock, Intake], At(9)));

        PlanningAssessmentCheckpoint checkpoint = tracker.Capture();
        Assert.Equal<PlanningRequestVersion>([First, other], checkpoint.Assessments.Select(record => record.Version));
        Assert.Equal<PlanningDependency>([Stock, Intake], checkpoint.Assessments[0].Dependencies);

        var restored = new PlanningAssessmentTracker(checkpoint);
        Assert.False(restored.CanAssess(First, At(8), [Intake, Stock]));
        Assert.True(restored.CanAssess(First, At(9), [Intake, Stock]));
        Assert.True(restored.Record(new(First, At(9), PlanningAssessmentBlocker.CouncilDeferred, [Intake, Stock])));
        Assert.False(restored.CanAssess(First, At(10), [Intake, Stock]));
        Assert.Equal(At(9), restored.Find(First)?.AssessedAt);
    }

    [Fact]
    public void ContradictoryDependenciesCannotRepresentOneCommittedOwnerView()
    {
        var tracker = new PlanningAssessmentTracker();

        Assert.Throws<ArgumentException>(() => tracker.Record(new(First, At(6), PlanningAssessmentBlocker.None,
            [Stock, Stock with { Value = 4 }])));
        Assert.Throws<ArgumentException>(() => tracker.Record(new(First, At(6), PlanningAssessmentBlocker.None, [Stock], At(6))));
        Assert.Null(tracker.Find(First));
    }

    private static SimulationTime At(ulong milliseconds) => new(milliseconds);
}
