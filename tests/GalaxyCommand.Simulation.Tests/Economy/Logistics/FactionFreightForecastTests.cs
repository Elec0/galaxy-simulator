namespace GalaxyCommand.Simulation.Tests;

public sealed class FactionFreightForecastTests
{
    private static readonly InventoryId Source = new(1);
    private static readonly InventoryId FirstDestination = new(2);
    private static readonly InventoryId SecondDestination = new(3);
    private static readonly LocationId Home = new(1);
    private static readonly LocationId First = new(2);
    private static readonly LocationId Second = new(3);
    private static readonly MaterialId Cargo = new(1);
    private static readonly TransportTiming Timing = new(SimulationDuration.Zero, new(1_000), new(1_000));

    [Fact]
    public void FollowUpStartsFromTheFirstDestinationAfterItsUnloadingCompletes()
    {
        ForecastFixture fixture = CreateFixture(9);
        FactionFreightOption first = fixture.InitialTrip(4);
        var request = new FactionFreightRequest(SecondDestination, Second, Cargo, new(5), new(46), Source);

        FactionFreightOption continuation = Assert.Single(fixture.Forecast(first, request).Options);

        Assert.Equal(new SimulationTime(18), first.DeliveredAt);
        Assert.Equal(first.DeliveredAt, continuation.StartsAt);
        Assert.Equal(new SimulationTime(46), continuation.DeliveredAt);
        Assert.Equal(FactionFreightBlocker.DeliveryWindow,
            fixture.Forecast(first, request with { LatestDelivery = new SimulationTime(45) }).Blocker);
        Assert.Equal(Home, fixture.Ship.LocationId);
        Assert.Null(fixture.Ship.ActiveJobId);
        Assert.Empty(fixture.Board.Jobs);
        Assert.Empty(fixture.Board.Demands);
        Assert.Equal(new Quantity(9), fixture.Inventories.Get(Source)!.Available(Cargo));
    }

    [Fact]
    public void SeparateOffersCannotDoubleCountTheFirstTripsSourceStock()
    {
        ForecastFixture fixture = CreateFixture(8);
        FactionFreightOption first = fixture.InitialTrip(4);
        fixture.Board.PublishSupply(fixture.Ids, Source, Home, Cargo, new(8));
        var request = new FactionFreightRequest(SecondDestination, Second, Cargo, new(5), RequiredSourceInventoryId: Source);

        Assert.Equal(FactionFreightBlocker.InsufficientSourceStock, fixture.Forecast(first, request).Blocker);
    }

    [Fact]
    public void FollowUpRespectsRoomLeftByTheFirstDeliveryAtASharedDestination()
    {
        ForecastFixture fixture = CreateFixture(9, firstCapacity: 7);
        FactionFreightOption first = fixture.InitialTrip(4);
        var request = new FactionFreightRequest(FirstDestination, First, Cargo, new(4), RequiredSourceInventoryId: Source);

        Assert.Equal(FactionFreightBlocker.DestinationCapacity, fixture.Forecast(first, request).Blocker);
        Assert.Single(fixture.Forecast(first, request with { Quantity = new(3) }).Options);
    }

    [Fact]
    public void FirstLoadingCanFreeIntakeSpaceForADeliveryBackToThatInventory()
    {
        ForecastFixture fixture = CreateFixture(9);
        FactionFreightOption first = fixture.InitialTrip(4);
        fixture.Inventories.Get(SecondDestination)!.Add(Cargo, new(5));
        fixture.Board.PublishSupply(fixture.Ids, SecondDestination, Second, Cargo, new(5));
        var request = new FactionFreightRequest(Source, Home, Cargo, new(4), RequiredSourceInventoryId: SecondDestination);

        Assert.Single(fixture.Forecast(first, request).Options);
        Assert.Equal(FactionFreightBlocker.DestinationCapacity,
            fixture.Forecast(first, request with { Quantity = new(5) }).Blocker);
        Assert.Equal(Quantity.Zero, fixture.Inventories.Get(Source)!.RemainingCapacity);
    }

    [Fact]
    public void StalePredecessorStockAndFollowUpAccessAreRejectedWithoutPlanningEffects()
    {
        ForecastFixture fixture = CreateFixture(4);
        FactionFreightOption first = fixture.InitialTrip(4);
        fixture.Inventories.Get(SecondDestination)!.Add(Cargo, new(5));
        fixture.Board.PublishSupply(fixture.Ids, SecondDestination, Second, Cargo, new(5));
        var request = new FactionFreightRequest(Source, Home, Cargo, new(4), RequiredSourceInventoryId: SecondDestination);

        Assert.Equal(FactionFreightBlocker.AccessDenied,
            fixture.Forecast(first, request, (_, inventory) => inventory != SecondDestination).Blocker);
        fixture.Inventories.Get(Source)!.RemoveAvailable(Cargo, new(1));
        Assert.Equal(FactionFreightBlocker.InsufficientSourceStock, fixture.Forecast(first, request).Blocker);
        Assert.Empty(fixture.Board.Jobs);
    }

    [Fact]
    public void ContinuationChargesPredecessorAndRetainsTheFirstVerifiedContinuation()
    {
        ForecastFixture fixture = CreateFixture(9);
        FactionFreightOption first = fixture.InitialTrip(4);
        fixture.Board.PublishSupply(fixture.Ids, Source, Home, Cargo, new(9));
        var request = new FactionFreightRequest(SecondDestination, Second, Cargo, new(5), RequiredSourceInventoryId: Source);

        FactionFreightAssessment noBudget = fixture.Forecast(first, request, canSpendQuoteCheck: () => false);
        Assert.True(noBudget.BudgetExhausted);
        Assert.Null(noBudget.Blocker);
        Assert.Empty(noBudget.Options);
        int budget = 2;
        FactionFreightAssessment oneContinuation = fixture.Forecast(first, request, canSpendQuoteCheck: () => budget-- > 0);

        Assert.True(oneContinuation.BudgetExhausted);
        Assert.Null(oneContinuation.Blocker);
        Assert.Equal(first.OfferId, Assert.Single(oneContinuation.Options).OfferId);
        Assert.Empty(fixture.Board.Jobs);
    }

    private static ForecastFixture CreateFixture(ulong stock, ulong firstCapacity = 16)
    {
        var inventories = new InventoryRegistry();
        var source = new Inventory(Source, new(stock));
        source.Add(Cargo, new(stock));
        inventories.Add(source);
        inventories.Add(new Inventory(FirstDestination, new(firstCapacity)));
        inventories.Add(new Inventory(SecondDestination, new(16)));
        var cargoHold = new InventoryId(4);
        inventories.Add(new Inventory(cargoHold, new(8)));
        var ship = new Freighter(new(1), Home, cargoHold);
        var graph = new RouteGraph();
        graph.AddLocation(Home);
        graph.AddLocation(First);
        graph.AddLocation(Second);
        graph.AddRoute(Home, First, new(10));
        graph.AddRoute(First, Home, new(7));
        graph.AddRoute(Home, Second, new(11));
        graph.AddRoute(First, Second, new(13));
        graph.AddRoute(Second, Home, new(3));
        var board = new TransportBoard();
        var ids = new TransportIdSequences();
        board.PublishSupply(ids, Source, Home, Cargo, new(stock));
        return new(board, ids, inventories, graph, ship);
    }

    private sealed record ForecastFixture(
        TransportBoard Board,
        TransportIdSequences Ids,
        InventoryRegistry Inventories,
        RouteGraph Graph,
        Freighter Ship)
    {
        internal FactionFreightOption InitialTrip(ulong units) =>
            Assert.Single(LogisticsSystem.AssessFactionFreight(Board, [Ship], Inventories, Graph, Timing,
                new(FirstDestination, First, Cargo, new(units), RequiredSourceInventoryId: Source), default).Options);

        internal FactionFreightAssessment Forecast(FactionFreightOption first, FactionFreightRequest request,
            Func<ShipId, InventoryId, bool>? canUseEndpoint = null, Func<bool>? canSpendQuoteCheck = null) =>
            LogisticsSystem.AssessFactionFreightContinuation(first, request, Board, Ship, Inventories, Graph, Timing,
                canUseEndpoint, canSpendQuoteCheck);
    }
}
