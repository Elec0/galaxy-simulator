using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class PlanningClaimsTests
{
    private static readonly ShipId Freighter = new(1);
    private static readonly InventoryId Station = new(1);
    private static readonly MaterialId Regulator = new(1);

    [Fact]
    public void FreighterCannotBeOccupiedByTwoTripsUntilItHasBeenReleased()
    {
        var patrol = new ShipOccupancyClaim(Freighter, At(0), At(5));
        var yard = new ShipOccupancyClaim(Freighter, At(4), At(6));

        Assert.True(PlanningClaims.Check([patrol]).Feasible);
        PlanningClaimCheck exclusive = PlanningClaims.Check([yard], committed: [patrol]);
        Assert.Equal(PlanningClaimFailure.ExclusiveOccupancy, exclusive.Failure);
        Assert.Equal(At(4), exclusive.At);
        Assert.True(PlanningClaims.Check([yard with { From = At(5) }], committed: [patrol]).Feasible);
    }

    [Fact]
    public void ProductionFacilityOccupancyConflictsOnlyWithTheSameFacility()
    {
        var firstJob = new ProductionFacilityOccupancyClaim(new(1), At(0), At(5));
        var secondJob = new ProductionFacilityOccupancyClaim(new(1), At(4), At(8));
        var ship = new ShipOccupancyClaim(Freighter, At(0), At(9));

        Assert.True(PlanningClaims.Check([firstJob, ship]).Feasible);
        Assert.Equal(PlanningClaimFailure.ExclusiveOccupancy, PlanningClaims.Check([firstJob, secondJob]).Failure);
        Assert.True(PlanningClaims.Check([firstJob, secondJob with { From = At(5) }]).Feasible);
        var grouped = PlanningClaims.GroupInteracting([new("ship", [ship]), new("first", [firstJob]), new("second", [secondJob])]);
        Assert.Collection(grouped,
            group => Assert.Equal<string>(["first", "second"], group),
            group => Assert.Equal<string>(["ship"], group));
    }

    [Fact]
    public void StockChecksCumulativeConsumptionAndOnlyReceiptsAvailableAtTheDraw()
    {
        var military = new InventoryConsumptionClaim(Station, Regulator, new(6), At(2));
        var industry = new InventoryConsumptionClaim(Station, Regulator, new(5), At(3));
        var pool = new PlanningStockPool(Station, Regulator, new(8), [new(At(5), new(3))]);

        Assert.True(PlanningClaims.Check([industry], [pool]).Feasible);
        PlanningClaimCheck shortage = PlanningClaims.Check([industry], [pool], [military]);
        Assert.Equal(PlanningClaimFailure.StockShortage, shortage.Failure);
        Assert.Equal(At(3), shortage.At);
        Assert.Equal(new Quantity(3), shortage.Shortfall);
        Assert.True(PlanningClaims.Check([industry], [pool with { Receipts = [new(At(3), new(3))] }], [military]).Feasible);
    }

    [Fact]
    public void PairwiseCompatibleStockDrawsCanFailAsAGroup()
    {
        InventoryConsumptionClaim[] draws =
        [
            new(Station, Regulator, new(3), At(1)),
            new(Station, Regulator, new(3), At(2)),
            new(Station, Regulator, new(3), At(3)),
        ];
        PlanningStockPool[] stock = [new(Station, Regulator, new(8))];

        Assert.True(PlanningClaims.Check(draws.Take(2), stock).Feasible);
        Assert.True(PlanningClaims.Check(draws.Skip(1), stock).Feasible);
        Assert.True(PlanningClaims.Check([draws[0], draws[2]], stock).Feasible);
        Assert.Equal(PlanningClaimFailure.StockShortage, PlanningClaims.Check(draws, stock).Failure);
    }

    [Fact]
    public void IntakeClaimsAccumulateAcrossIndependentArrivalsAndLinkTheirOptions()
    {
        var patrol = new InventoryIntakeClaim(Station, new(4), At(3));
        var yard = new InventoryIntakeClaim(Station, new(5), At(4));
        var separate = new InventoryIntakeClaim(new(2), new(7), At(4));
        PlanningIntakePool[] pools = [new(Station, new(8)), new(new(2), new(7))];

        Assert.True(PlanningClaims.Check([patrol, separate], intake: pools).Feasible);
        Assert.True(PlanningClaims.Check([yard, separate], intake: pools).Feasible);
        PlanningClaimCheck blocked = PlanningClaims.Check([yard, separate], committed: [patrol], intake: pools);
        Assert.Equal(PlanningClaimFailure.IntakeShortage, blocked.Failure);
        Assert.Equal(new Quantity(1), blocked.Shortfall);
        Assert.Equal(At(4), blocked.At);
        Assert.Equal(PlanningClaimFailure.IntakeViewMissing, PlanningClaims.Check([yard]).Failure);

        var groups = PlanningClaims.GroupInteracting(
            [new("unrelated", [separate]), new("yard", [yard]), new("patrol", [patrol])], intake: pools);
        Assert.Collection(groups,
            group => Assert.Equal<string>(["patrol", "yard"], group),
            group => Assert.Equal<string>(["unrelated"], group));
    }

    [Fact]
    public void IndependentShipsAndStockPoolsCanCoexist()
    {
        PlanningClaim[] claims =
        [
            new ShipOccupancyClaim(Freighter, At(0), At(5)),
            new ShipOccupancyClaim(new(2), At(0), At(5)),
            new InventoryConsumptionClaim(Station, Regulator, new(8), At(3)),
            new InventoryConsumptionClaim(new(2), Regulator, new(5), At(2)),
        ];

        Assert.True(PlanningClaims.Check(claims,
            [new(Station, Regulator, new(8)), new(new(2), Regulator, new(5))]).Feasible);
        Assert.Equal(PlanningClaimFailure.StockViewMissing, PlanningClaims.Check(claims, []).Failure);
    }

    [Fact]
    public void InteractingGroupsJoinAThreeWayStockShortageAndAnOverlappingTrip()
    {
        PlanningClaimGroup[] choices =
        [
            new("reserve", [new InventoryConsumptionClaim(Station, Regulator, new(3), At(1))]),
            new("defense", [new InventoryConsumptionClaim(Station, Regulator, new(3), At(2))]),
            new("shipyard", [new InventoryConsumptionClaim(Station, Regulator, new(3), At(3)),
                new ShipOccupancyClaim(Freighter, At(3), At(6))]),
            new("patrol", [new ShipOccupancyClaim(Freighter, At(4), At(8))]),
            new("later", [new ShipOccupancyClaim(Freighter, At(8), At(10)),
                new InventoryConsumptionClaim(Station, Regulator, new(3), At(8))]),
        ];

        var groups = PlanningClaims.GroupInteracting(choices.Reverse(),
            [new(Station, Regulator, new(8), [new(At(7), new(6))])]);

        Assert.Collection(groups,
            group => Assert.Equal<string>(["defense", "patrol", "reserve", "shipyard"], group),
            group => Assert.Equal<string>(["later"], group));
    }

    private static SimulationTime At(ulong milliseconds) => new(milliseconds);
}
