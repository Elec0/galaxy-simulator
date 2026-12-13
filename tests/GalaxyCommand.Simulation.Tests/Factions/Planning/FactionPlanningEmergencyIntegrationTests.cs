using GalaxyCommand.Simulation;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class FactionPlanningEmergencyIntegrationTests
{
    [Fact]
    public void TheCouncilReleasesAnEarlierTripAtItsArrivalBoundaryForEssentialDelivery()
    {
        (EconomicRuntimeCoordinator runtime, FactionPlanningDomain planning, TransportBoard board,
            InventoryRegistry inventories, TransportTiming timing) = CreateScenario();
        PrincipalId faction = new(1);
        MaterialId material = new(1);
        InventoryId source = new(2);
        InventoryId routineYard = new(3);
        InventoryId defenseDepot = new(4);
        planning.Submit(faction, CouncilRole.Industry, new(1),
            new FreightPlanningTerms(routineYard, new(3), material, new(6), new(30_000)),
            outcomes: [new("industry", CouncilOutcomeTier.ExistingCommitment)]);
        EconomicReconciliationResult first = runtime.Reconcile(SimulationTime.Zero, timing);
        TransportEventProposal arrival = Assert.Single(first.TransportAdvance.Commit.EventProposals);
        TransportJob lower = Assert.Single(board.Jobs);
        Assert.Equal(TransportJobStatus.TravelingToSource, lower.Status);

        planning.Submit(faction, CouncilRole.Military, new(2),
            new FreightPlanningTerms(defenseDepot, new(4), material, new(1), new(3_000)),
            outcomes: [new("defense", CouncilOutcomeTier.EssentialOperation)]);
        runtime.Reconcile(new(500), timing);
        Assert.Equal(TransportJobStatus.TravelingToSource, lower.Status);
        Assert.NotNull(planning.FindEmergencyRelease(lower.Id));

        TransportEventReconciliationResult released = runtime.HandleTransportEvent(arrival.Event, timing, arrival.Timestamp);
        Assert.Equal(ScheduledEventDisposition.Applied, released.Disposition);
        Assert.Empty(released.Continuation.EventProposals);
        Assert.Equal(TransportJobStatus.Cancelled, lower.Status);
        Assert.Equal(new Quantity(16), inventories.Get(source)!.Available(material));
        Assert.Equal(Quantity.Zero, inventories.Get(new InventoryId(1))!.Stored(material));

        runtime.Reconcile(arrival.Timestamp, timing);
        Assert.Contains(board.Jobs, job => job.Id != lower.Id && job.DestinationInventoryId == defenseDepot);
    }

    [Fact]
    public void ADelayedAdmittedTripMissesItsRequestCutoffWithoutGivingUpCargo()
    {
        (EconomicRuntimeCoordinator runtime, FactionPlanningDomain planning, TransportBoard board,
            InventoryRegistry inventories, TransportTiming timing) = CreateScenario();
        MaterialId material = new(1);
        InventoryId destination = new(3);
        PlanningRequest request = planning.Submit(new(1), CouncilRole.Industry, new(1),
            new FreightPlanningTerms(destination, new(3), material, new(6), new(20_000)));
        EconomicReconciliationResult first = runtime.Reconcile(SimulationTime.Zero, timing);
        inventories.Get(destination)!.Add(material, new Quantity(20));
        IReadOnlyList<TransportEventProposal> events = first.TransportAdvance.Commit.EventProposals;
        while (events.Count != 0)
        {
            TransportEventProposal next = Assert.Single(events);
            events = runtime.HandleTransportEvent(next.Event, timing, next.Timestamp).Continuation.EventProposals;
        }
        TransportJob job = Assert.Single(board.Jobs);
        Assert.Equal(TransportJobStatus.WaitingForDestinationCapacity, job.Status);

        runtime.Reconcile(new(20_000), timing);

        Assert.Equal(PlanningRequestDisposition.Unfulfilled, planning.Find(request.Version)!.Disposition);
        Assert.Equal(TransportJobStatus.WaitingForDestinationCapacity, job.Status);
        Assert.Equal(new Quantity(6), inventories.Get(new InventoryId(1))!.Stored(material));
    }

    private static (EconomicRuntimeCoordinator Runtime, FactionPlanningDomain Planning, TransportBoard Board,
        InventoryRegistry Inventories, TransportTiming Timing) CreateScenario()
    {
        PrincipalId faction = new(1);
        ShipId ship = new(1);
        MaterialId material = new(1);
        InventoryId source = new(2);
        InventoryId routineYard = new(3);
        InventoryId defenseDepot = new(4);
        var inventories = new InventoryRegistry();
        foreach (InventoryId id in new[] { new InventoryId(1), source, routineYard, defenseDepot })
            inventories.Add(new Inventory(id, new Quantity(20)));
        inventories.Get(source)!.Add(material, new Quantity(16));
        var board = new TransportBoard();
        var ships = new ShipRegistry();
        ships.AddFreighter(ship, new LocationId(1), new InventoryId(1));
        var ids = new TransportIdSequences();
        board.PublishSupply(ids, source, new(2), material, new(16));

        var delegation = new FactionPlanningDelegation(faction, ship, new CommandSourceId("faction-emergency"));
        var planning = new FactionPlanningDomain([delegation]);
        var controller = new ActorController(ActorControllerKind.Autonomous, delegation.Controller);
        var authority = new PlanningDirectionAuthority(delegation, new(controller, controller, null, null, new(1)));
        var navigation = new HierarchicalLogisticsNavigation(new Dictionary<LocationId, SystemPosition>
        {
            [new(1)] = GameSessionTestFixture.Position(0, 0),
            [new(2)] = GameSessionTestFixture.Position(1_000, 0),
            [new(3)] = GameSessionTestFixture.Position(10_000, 0),
            [new(4)] = GameSessionTestFixture.Position(1_300, 0),
        }, new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1)));
        var timing = new TransportTiming(SimulationDuration.Zero, new(1_000), new(1_000));
        var runtime = new EconomicRuntimeCoordinator(
            new Dictionary<FacilityId, ProductionLine>(), new Dictionary<FacilityId, MaterialId>(),
            new Dictionary<FacilityId, LocationId>(), new Dictionary<FacilityId, ConstructionProcess>(),
            new Dictionary<FacilityId, LocationId>(), inventories, board, ships, navigation,
            new ProductionIdSequences(), ids, new IdSequence<ReservationId>(), new IdSequence<CapacityReservationId>())
        {
            Planning = planning,
            CanControlFactionFreighter = claim => claim == delegation,
            CaptureFactionDirectionAuthority = candidate => candidate == ship ? authority : null,
        };
        return (runtime, planning, board, inventories, timing);
    }
}
