using GalaxyCommand.Simulation;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class FactionPlanningLifecycleTests
{
    private static readonly PrincipalId Faction = new(1);
    private static readonly PlanningObjectiveId Objective = new(10);
    private static readonly FreightPlanningTerms Patrol = new(new(2), new(2), new(1), new(8));

    [Fact]
    public void RenewalAndRevisionPreserveIdentityAndInvalidateThePriorVersion()
    {
        var planning = new FactionPlanningDomain();
        PlanningRequest original = planning.Submit(Faction, CouncilRole.Military, Objective, Patrol, reviewBy: new(4));
        PlanningRequest renewed = planning.Renew(original.Version, new(5));
        PlanningRequest revised = planning.Revise(renewed.Version, Patrol with { Quantity = new(4) });

        Assert.Equal(original.Version.Id, revised.Version.Id);
        Assert.Equal(3UL, revised.Version.Revision);
        Assert.Equal(Patrol, renewed.Terms);
        Assert.Equal(new SimulationTime(5), renewed.ReviewBy);
        Assert.Equal(PlanningRequestDisposition.Superseded, planning.Find(original.Version)!.Disposition);
        Assert.False(planning.IsCurrent(renewed.Version));
        Assert.True(planning.IsCurrent(revised.Version));
    }

    [Fact]
    public void ReplacementClosesThePreviousRequestAndLinksTheNewNeed()
    {
        var planning = new FactionPlanningDomain();
        PlanningRequest original = planning.Submit(Faction, CouncilRole.Military, Objective, Patrol);
        PlanningRequest replacement = planning.Replace(original.Version, new(11),
            Patrol with { DestinationInventory = new(3), Destination = new(3) });

        Assert.NotEqual(original.Version.Id, replacement.Version.Id);
        Assert.Equal(original.Version.Id, replacement.Predecessor);
        Assert.Equal(1UL, replacement.Version.Revision);
        Assert.Equal(PlanningRequestDisposition.Superseded, planning.Find(original.Version)!.Disposition);
        Assert.False(planning.IsCurrent(original.Version));
    }

    [Fact]
    public void StaleUpdateCannotChangeTheCurrentRequest()
    {
        var planning = new FactionPlanningDomain();
        PlanningRequest original = planning.Submit(Faction, CouncilRole.Military, Objective, Patrol);
        PlanningRequest revised = planning.Revise(original.Version, Patrol with { Quantity = new(4) });

        Assert.Throws<InvalidOperationException>(() => planning.Renew(original.Version, new(5)));
        Assert.True(planning.IsCurrent(revised.Version));
    }
}
