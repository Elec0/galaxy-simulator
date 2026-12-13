using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class CouncilDisputeTests
{
    private static readonly PrincipalId Faction = new(1);

    [Fact]
    public void AContinuingTradeoffRetainsItsIdentityAcrossDormancyAndANewBid()
    {
        var ledger = new CouncilDisputes();
        CouncilDisputeGroup initial = Assert.Single(ledger.Reconcile(Faction, [[new(1), new(2)]], [new(1), new(2)]));
        CouncilDisputeId id = Assert.Single(initial.DisputeIds);

        Assert.Empty(ledger.Reconcile(Faction, [], [new(1), new(2)]));
        Assert.Equal(CouncilDisputeStatus.Dormant, ledger.Find(id)?.Status);
        CouncilDisputeGroup joined = Assert.Single(
            ledger.Reconcile(Faction, [[new(3), new(2), new(1)]], [new(1), new(2), new(3)]));

        Assert.Equal(id, Assert.Single(joined.DisputeIds));
        Assert.Equal<PlanningRequestId>([new(1), new(2), new(3)], joined.Requests);
        ledger.MarkResolved(joined);
        Assert.Equal(CouncilDisputeStatus.Closed, ledger.Find(id)?.Status);

        CouncilDisputeGroup reopened = Assert.Single(
            ledger.Reconcile(Faction, [[new(1), new(2), new(3)]], [new(1), new(2), new(3)]));
        Assert.Equal(id, Assert.Single(reopened.DisputeIds));
    }

    [Fact]
    public void LinkingDisputesNeverIncreasesOrConsumesAnUnusedAllowanceIfRoundCannotBeSpent()
    {
        var ledger = new CouncilDisputes();
        var separate = ledger.Reconcile(Faction, [[new(4), new(3)], [new(2), new(1)]], [new(1), new(2), new(3), new(4)]);
        CouncilDisputeId freight = Assert.Single(separate[0].DisputeIds);
        CouncilDisputeId stock = Assert.Single(separate[1].DisputeIds);
        Assert.True(ledger.TrySpendRevision([freight]));

        CouncilDisputeGroup joint = Assert.Single(
            ledger.Reconcile(Faction, [[new(1), new(2), new(3), new(4)]], [new(1), new(2), new(3), new(4)]));
        Assert.Equal<CouncilDisputeId>([freight, stock], joint.DisputeIds);
        Assert.False(ledger.TrySpendRevision(joint.DisputeIds));

        var split = ledger.Reconcile(Faction, [[new(3), new(4)], [new(1), new(2)]], [new(1), new(2), new(3), new(4)]);
        Assert.Equal(freight, Assert.Single(split[0].DisputeIds));
        Assert.Equal(stock, Assert.Single(split[1].DisputeIds));
        Assert.False(ledger.TrySpendRevision(split[0].DisputeIds));
        Assert.True(ledger.TrySpendRevision(split[1].DisputeIds));
    }

    [Fact]
    public void SplitDescendantInheritsRoundAndCanFindPriorDecisionInSavedHistory()
    {
        var ledger = new CouncilDisputes();
        PlanningRequestId[] live = [new(1), new(2), new(3), new(4)];
        CouncilDisputeGroup joint = Assert.Single(ledger.Reconcile(Faction, [live], live));
        CouncilDisputeId original = Assert.Single(joint.DisputeIds);
        Assert.True(ledger.TrySpendRevision(joint.DisputeIds));
        var selection = CouncilPolicy.Decide(new(), [new CouncilOption("yard", [])]);
        PlanningRequestVersion[] versions = live.Select(id => new PlanningRequestVersion(id, 1)).ToArray();
        ledger.RecordDecision(joint, new(5), versions, selection, [versions[0]], true, "same-view");
        ledger.RecordDecision(joint, new(5), versions.Reverse(), selection, [versions[0]], true, "same-view");

        var restored = new CouncilDisputes(ledger.Capture());
        var split = restored.Reconcile(Faction, [[new(3), new(4)], [new(1), new(2)]], live);

        Assert.Equal(original, Assert.Single(split[0].DisputeIds));
        CouncilDisputeId descendant = Assert.Single(split[1].DisputeIds);
        Assert.NotEqual(original, descendant);
        Assert.Equal(original, restored.Find(descendant)?.SplitFrom);
        Assert.False(restored.TrySpendRevision(split[1].DisputeIds));

        CouncilDisputeDecision decision = Assert.Single(restored.Find(original)!.Decisions);
        Assert.Equal("yard", decision.SelectedOptionKey);
        Assert.Equal(versions[0], Assert.Single(decision.SelectedRequests));
        Assert.Equal("same-view", decision.EvidenceKey);
        Assert.True(decision.RevisionRequested);
    }

    [Fact]
    public void DifferentNeedsAtSameFactionGetNewIdentityAndAllowance()
    {
        var ledger = new CouncilDisputes();
        CouncilDisputeGroup old = Assert.Single(ledger.Reconcile(Faction, [[new(1), new(2)]], [new(1), new(2)]));
        Assert.True(ledger.TrySpendRevision(old.DisputeIds));

        CouncilDisputeGroup later = Assert.Single(ledger.Reconcile(Faction, [[new(3), new(4)]], [new(3), new(4)]));

        Assert.NotEqual(Assert.Single(old.DisputeIds), Assert.Single(later.DisputeIds));
        Assert.True(ledger.TrySpendRevision(later.DisputeIds));
    }
}
