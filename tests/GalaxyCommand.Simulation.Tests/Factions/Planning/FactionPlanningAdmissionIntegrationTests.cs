using GalaxyCommand.Simulation;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class FactionPlanningAdmissionIntegrationTests
{
    private static readonly PrincipalId Faction = GameSessionTestFixture.Principal;
    private static readonly InventoryId Source = new(3);
    private static readonly InventoryId Store = new(4);
    private static readonly MaterialId Regulators = new(1);
    private static readonly MaterialId DefenseAssembly = new(2);
    private static readonly MaterialId Controller = new(3);
    private static readonly FacilityId FirstLine = new(1);
    private static readonly FacilityId SecondLine = new(2);
    private static readonly SimulationTime Deadline = new(20_000);

    [Fact]
    public void CumulativeDestinationSpaceKeepsAFeasibleFreightWinnerReachable()
    {
        using GameSession session = CreateFreightDispute();

        session.AdvanceTo(SimulationTime.Zero);

        GameSessionCheckpoint checkpoint = Capture(session);
        TransportJobCheckpoint job = Assert.Single(checkpoint.Economy!.Transport.Board.Jobs)!;
        Assert.Equal(Store, job.DestinationInventoryId);
        Assert.Equal(new Quantity(4), job.Quantity);
        Assert.Single(checkpoint.Economy.Transport.Board.Demands);
        InventoryCheckpoint source = Inventory(session, Source);
        Reservation stock = Assert.Single(source.Reservations);
        Assert.Equal(new Quantity(4), stock.Quantity);
        Assert.Equal(PlanningRequestDisposition.Admitted, Disposition(session, CouncilRole.Military));
        Assert.Equal(PlanningRequestDisposition.Deferred, Disposition(session, CouncilRole.Industry));
        CouncilDisputeDecision decision = Assert.Single(Assert.Single(session.CaptureFactionDisputes().Disputes).Decisions);
        Assert.Single(decision.SelectedRequests);

        session.AdvanceTo(new(10_000));

        Assert.Equal(new Quantity(4), Stored(session, Store, Regulators));
        Assert.Equal(PlanningRequestDisposition.Satisfied, Disposition(session, CouncilRole.Military));
        Assert.Single(Capture(session).Economy!.Transport.Board.Jobs);
    }

    [Fact]
    public void AnAdmittedUnloadingClaimConstrainsTheNextFactionBeforeTheShipArrives()
    {
        using GameSession session = CreateFreightDispute(distinctFactions: true);

        session.AdvanceTo(SimulationTime.Zero);

        TransportJobCheckpoint job = Assert.Single(Capture(session).Economy!.Transport.Board.Jobs)!;
        Assert.Equal(new ShipId(1), job.ShipId);
        Assert.Equal(PlanningRequestDisposition.Admitted, Disposition(session, CouncilRole.Military));
        Assert.Equal(PlanningRequestDisposition.Blocked, Disposition(session, CouncilRole.Industry));
        Assert.Empty(session.CaptureFactionDisputes().Disputes);
    }

    [Fact]
    public void CompatibleInputsDoNotMakeOverlappingProductionOutputCapacityCompatible()
    {
        using GameSession session = CreateProductionSession(8, 2,
            [
                new(FirstLine, new Recipe([new(Regulators, new(1))], DefenseAssembly, new(5), new(2)),
                    new(1), Repeat: false, PlanningControlled: true),
                new(SecondLine, new Recipe([new(Regulators, new(1))], Controller, new(5), new(2)),
                    new(1), Repeat: false, PlanningControlled: true),
            ],
            [
                Request(CouncilRole.Military, FirstLine, DefenseAssembly, CouncilOutcomeTier.EssentialOperation),
                Request(CouncilRole.Industry, SecondLine, Controller, CouncilOutcomeTier.ExistingCommitment),
            ]);

        session.AdvanceTo(SimulationTime.Zero);

        Assert.NotNull(Line(session, FirstLine).ActiveJobId);
        Assert.Null(Line(session, SecondLine).ActiveJobId);
        Assert.Equal(new Quantity(1), Stored(session, Store, Regulators));
        Assert.Equal(PlanningRequestDisposition.Deferred, Disposition(session, CouncilRole.Industry));

        session.AdvanceTo(new(10_000));

        Assert.Equal(new Quantity(5), Stored(session, Store, DefenseAssembly));
        Assert.Equal(Quantity.Zero, Stored(session, Store, Controller));
        Assert.Empty(Line(session, SecondLine).Jobs);
    }

    [Fact]
    public void ProductionInputConsumptionMakesRoomForBothOutputsInAnInitiallyFullStore()
    {
        using GameSession session = CreateProductionSession(8, 8,
            [
                new(FirstLine, new Recipe([new(Regulators, new(4))], DefenseAssembly, new(4), new(2)),
                    new(1), Repeat: false, PlanningControlled: true),
                new(SecondLine, new Recipe([new(Regulators, new(4))], Controller, new(4), new(2)),
                    new(1), Repeat: false, PlanningControlled: true),
            ],
            [
                Request(CouncilRole.Military, FirstLine, DefenseAssembly, CouncilOutcomeTier.EssentialOperation),
                Request(CouncilRole.Industry, SecondLine, Controller, CouncilOutcomeTier.ExistingCommitment),
            ]);

        session.AdvanceTo(SimulationTime.Zero);

        Assert.NotNull(Line(session, FirstLine).ActiveJobId);
        Assert.NotNull(Line(session, SecondLine).ActiveJobId);
        Assert.Empty(session.CaptureFactionDisputes().Disputes);

        session.AdvanceTo(new(2_000));

        Assert.Equal(new Quantity(4), Stored(session, Store, DefenseAssembly));
        Assert.Equal(new Quantity(4), Stored(session, Store, Controller));
    }

    [Fact]
    public void RestoredBlockedProductionWakesWhenTheOrdinaryOwnerStoresItsRequiredStock()
    {
        using GameSession original = CreateProductionSession(20, 0,
            [
                new(FirstLine, new Recipe([], Regulators, new(6), new(4)), new(1), Repeat: false),
                new(SecondLine, new Recipe([new(Regulators, new(6))], DefenseAssembly, new(1), new(2)),
                    new(1), Repeat: false, PlanningControlled: true),
            ],
            [Request(CouncilRole.Military, SecondLine, DefenseAssembly, CouncilOutcomeTier.EssentialOperation)]);

        original.AdvanceTo(new(2_000));

        Assert.Equal(PlanningRequestDisposition.Blocked, Disposition(original, CouncilRole.Military));
        Assert.Empty(Line(original, SecondLine).Jobs);
        Assert.Equal(Quantity.Zero, Stored(original, Store, Regulators));
        using GameSession resumed = Restore(original);

        resumed.AdvanceTo(new(3_999));
        Assert.Equal(PlanningRequestDisposition.Blocked, Disposition(resumed, CouncilRole.Military));
        Assert.Empty(Line(resumed, SecondLine).Jobs);

        original.AdvanceTo(new(4_000));
        resumed.AdvanceTo(new(4_000));
        Assert.Equal(PlanningRequestDisposition.Admitted, Disposition(resumed, CouncilRole.Military));
        Assert.Equal(new SimulationTime(6_000), Assert.Single(Line(resumed, SecondLine).Jobs)!.CompletesAt);
        Assert.Equal(Line(original, SecondLine).ActiveJobId, Line(resumed, SecondLine).ActiveJobId);
        Assert.Equal(Quantity.Zero, Stored(resumed, Store, Regulators));

        original.AdvanceTo(new(6_000));
        resumed.AdvanceTo(new(6_000));
        Assert.Equal(PlanningRequestDisposition.Satisfied, Disposition(resumed, CouncilRole.Military));
        Assert.Equal(Disposition(original, CouncilRole.Military), Disposition(resumed, CouncilRole.Military));
        Assert.Equal(new Quantity(1), Stored(resumed, Store, DefenseAssembly));
        Assert.Empty(resumed.CaptureFactionDisputes().Disputes);
    }

    private static GameSession CreateFreightDispute(bool distinctFactions = false)
    {
        SystemPosition at = GameSessionTestFixture.Position(0, 0);
        PrincipalId industryFaction = distinctFactions ? new(2) : Faction;
        var navigation = new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1));
        InitialShipSetup[] ships = [
            new(new(1), new(1), new(1), Faction, GameSessionTestFixture.Design, at,
                new ActorController(ActorControllerKind.Autonomous, new("stock-freighter-a"))),
            new(new(2), new(2), new(2), industryFaction, GameSessionTestFixture.Design, at,
                new ActorController(ActorControllerKind.Autonomous, new("stock-freighter-b"))),
        ];
        var economy = new GameSessionEconomySetup(
            [new(Source, new(20), [new(Regulators, new(8))]), new(Store, new(6), [])],
            [new(FirstLine, Source, new(1), at), new(SecondLine, Store, new(2), at)],
            [new(FirstLine, new Recipe([], Regulators, new(1), new(100)), new(1), Repeat: false)],
            [], [], [], [new(new(1), new(1)), new(new(2), new(1))],
            new HierarchicalLogisticsNavigation(new Dictionary<LocationId, SystemPosition> { [new(1)] = at, [new(2)] = at }, navigation),
            new TransportTiming(SimulationDuration.Zero, new(2), new(2)),
            initialPlanningRequests:
            [
                new(Faction, CouncilRole.Military, new(1), new FreightPlanningTerms(Store, new(2), Regulators, new(4), Deadline),
                    Outcomes: [new("defense", CouncilOutcomeTier.EssentialOperation)]),
                new(industryFaction, CouncilRole.Industry, new(2), new FreightPlanningTerms(Store, new(2), Regulators, new(4), Deadline),
                    Outcomes: [new("controller", CouncilOutcomeTier.ExistingCommitment)]),
            ],
            planningDelegations:
            [
                new(Faction, new(1), new("stock-freighter-a")),
                new(industryFaction, new(2), new("stock-freighter-b")),
            ]);
        RelationshipSetup? relationships = distinctFactions ? new(
            [new PrincipalDefinition(Faction, new PrincipalContentId("test-player"), "Test Player"),
             new PrincipalDefinition(industryFaction, new PrincipalContentId("test-industry"), "Test Industry")],
            Faction, GameSessionTestFixture.StandingPolicy, []) : null;
        return Start(economy, navigation, ships, relationships);
    }

    private static GameSession CreateProductionSession(ulong capacity, ulong regulators, ProductionFacilitySetup[] production,
        InitialPlanningRequest[] requests)
    {
        SystemPosition at = GameSessionTestFixture.Position(0, 0);
        var navigation = new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1));
        var economy = new GameSessionEconomySetup(
            [new(Store, new(capacity), regulators == 0 ? [] : [new(Regulators, new(regulators))])],
            production.Select(line => new EconomyFacilitySetup(line.FacilityId, Store, new(line.FacilityId.Value), at)),
            production, [], [], [], [],
            new HierarchicalLogisticsNavigation(production.ToDictionary(line => new LocationId(line.FacilityId.Value), _ => at), navigation),
            new TransportTiming(SimulationDuration.Zero, new(2), new(2)), initialPlanningRequests: requests);
        return Start(economy, navigation, []);
    }

    private static GameSession Start(GameSessionEconomySetup economy, DirectLocalNavigationPlanner navigation,
        InitialShipSetup[] ships, RelationshipSetup? relationships = null)
    {
        var setup = new GameSessionSetup([new StarSystem(GameSessionTestFixture.System, "System")], ships,
            new ConnectorTopology([], []), [], economy, relationships ?? GameSessionTestFixture.Relationships,
            GameSessionTestFixture.RootSeed, 256, GameSessionTestFixture.Player);
        return new(setup, navigation);
    }

    private static InitialPlanningRequest Request(CouncilRole role, FacilityId facility, MaterialId output, CouncilOutcomeTier tier) =>
        new(Faction, role, new(facility.Value), new ProductionPlanningTerms(facility, output, Deadline),
            Outcomes: [new(FormattableString.Invariant($"stock/{facility.Value}"), tier, Deadline)]);

    private static GameSessionCheckpoint Capture(GameSession session) => session.CaptureCheckpoint().Value!;

    private static PlanningRequestDisposition Disposition(GameSession session, CouncilRole role) =>
        session.CaptureFactionPlanningRequests().Single(request => request.Role == role).Disposition;

    private static ProductionLineCheckpoint Line(GameSession session, FacilityId facility) =>
        Capture(session).Economy!.Production.Lines.Single(line => line?.FacilityId == facility)!;

    private static InventoryCheckpoint Inventory(GameSession session, InventoryId inventory) =>
        Capture(session).Lifecycle.Inventories.Inventories.Single(state => state.Id == inventory);

    private static Quantity Stored(GameSession session, InventoryId inventory, MaterialId material) =>
        Inventory(session, inventory).StoredMaterials.SingleOrDefault(entry => entry.MaterialId == material)?.Quantity ?? Quantity.Zero;

    private static GameSession Restore(GameSession original)
    {
        SaveJsonLimits limits = new(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.Parse("9696c646-0073-433a-ae2e-e9a4225774fe"),
            DateTimeOffset.UnixEpoch, "faction-stock-wake");
        var encoded = SaveContentTestFixture.Encode(original, metadata, limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Message);
        var restored = SaveContentTestFixture.Restore(encoded.Value!, limits, original);
        Assert.True(restored.IsSuccess, restored.Failure?.Message);
        return restored.Value!;
    }
}
