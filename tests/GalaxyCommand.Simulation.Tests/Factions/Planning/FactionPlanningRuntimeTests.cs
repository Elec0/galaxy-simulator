using GalaxyCommand.Simulation;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class FactionPlanningRuntimeTests
{
    private static readonly MaterialId Components = new(1);
    private static readonly InventoryId Source = new(2);
    private static readonly InventoryId PatrolDepot = new(3);
    private static readonly InventoryId Shipyard = new(4);

    [Fact]
    public void DefaultCharterAdmitsOnlyTheShipyardTripOnTheExistingTransportBoard()
    {
        using GameSession session = CreateFreighterDispute();

        session.AdvanceTo(SimulationTime.Zero);

        GameSessionCheckpoint checkpoint = session.CaptureCheckpoint().Value!;
        TransportJobCheckpoint job = Assert.Single(checkpoint.Economy!.Transport.Board.Jobs)!;
        Assert.Equal(Shipyard, job.DestinationInventoryId);
        Assert.Equal(new Quantity(6), job.Quantity);
        Assert.Equal(GameSessionTestFixture.Ship, job.ShipId);
        Assert.Single(checkpoint.Economy.Transport.Board.Demands);
        var requests = session.CaptureFactionPlanningRequests();
        Assert.Equal(PlanningRequestDisposition.Deferred,
            requests.Single(request => request.Role == CouncilRole.Military).Disposition);
        Assert.Equal(PlanningRequestDisposition.Admitted,
            requests.Single(request => request.Role == CouncilRole.Industry).Disposition);
        CouncilDisputeRecord dispute = Assert.Single(session.CaptureFactionDisputes().Disputes);
        Assert.Equal(requests.Single(request => request.Role == CouncilRole.Industry).Version,
            Assert.Single(Assert.Single(dispute.Decisions).SelectedRequests));
        Assert.All(session.CaptureFactionPlanningAssessments().Assessments, assessment =>
        {
            PlanningOptionAssessment option = Assert.Single(assessment.Options!);
            Assert.Equal(assessment.Version, option.Version);
            Assert.Contains(option.Claims, claim => claim is ShipOccupancyClaim occupancy
                && occupancy.Ship == GameSessionTestFixture.Ship);
        });
        Assert.Equal(2, dispute.Decisions[0].Options!.Count);
    }

    [Fact]
    public void DeferredPatrolResumesAfterTheWinningTripEvenAfterSaveAndRestore()
    {
        using GameSession original = CreateFreighterDispute();
        original.AdvanceTo(SimulationTime.Zero);
        SaveJsonLimits limits = new(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.Parse("800e3528-0921-450d-8629-c7cbe234f475"),
            DateTimeOffset.UnixEpoch, "faction-planning-test");
        var encoded = SaveContentTestFixture.Encode(original, metadata, limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Message);
        var decoded = SaveContentTestFixture.Restore(encoded.Value!, limits, original);
        Assert.True(decoded.IsSuccess, decoded.Failure?.Message);
        using GameSession restored = decoded.Value!;

        original.AdvanceTo(new(30_000));
        restored.AdvanceTo(new(30_000));

        Assert.Equal(original.CaptureFactionPlanningRequests().Select(request => (request.Version, request.Disposition)),
            restored.CaptureFactionPlanningRequests().Select(request => (request.Version, request.Disposition)));
        Assert.All(restored.CaptureFactionPlanningRequests(), request =>
            Assert.Equal(PlanningRequestDisposition.Satisfied, request.Disposition));
        Assert.Equal(2, restored.CaptureCheckpoint().Value!.Economy!.Transport.Board.Jobs.Count);
        Assert.Equal(Assert.Single(original.CaptureFactionDisputes().Disputes).Id,
            Assert.Single(restored.CaptureFactionDisputes().Disputes).Id);
    }

    [Fact]
    public void AHardCutoffWakesBlockedRequestsWithoutOtherWorldEvents()
    {
        using GameSession session = CreateFreighterDispute(delegated: false);
        session.AdvanceTo(SimulationTime.Zero);

        Assert.All(session.CaptureFactionPlanningRequests(), request =>
            Assert.Equal(PlanningRequestDisposition.Blocked, request.Disposition));
        session.AdvanceTo(new(14_001));

        Assert.Contains(session.EventRecords, item => item.Timestamp == new SimulationTime(12_001)
            && item.Kind is GameEventKind.FactionPlanningReevaluation);
        Assert.Contains(session.EventRecords, item => item.Timestamp == new SimulationTime(14_001)
            && item.Kind is GameEventKind.FactionPlanningReevaluation);
        Assert.All(session.CaptureFactionPlanningRequests(), request =>
            Assert.Equal(PlanningRequestDisposition.Unfulfilled, request.Disposition));
    }

    [Fact]
    public void UnrelatedStockChangeDoesNotReassessRequestsWaitingForDelegation()
    {
        using GameSession session = CreateFreighterDispute(delegated: false, sourceProductionWork: 1);
        session.AdvanceTo(new(2_000));

        Assert.Contains(session.EventRecords, item => item.Kind is GameEventKind.Economic { Event: EconomicEvent.ProductionComplete });
        Assert.All(session.CaptureFactionPlanningAssessments().Assessments, assessment =>
        {
            Assert.Equal(SimulationTime.Zero, assessment.AssessedAt);
            Assert.Equal(PlanningAssessmentBlocker.NoEligibleFreighter, assessment.Blocker);
        });
    }

    [Fact]
    public void OneTargetedRevisionServesBothRequestsSequentiallyWithTheSameFreighter()
    {
        using GameSession session = CreateFreighterDispute(essentialPatrol: true);
        session.AdvanceTo(SimulationTime.Zero);
        Assert.True(Assert.Single(session.CaptureFactionDisputes().Disputes).RevisionUsed);
        Assert.Equal(new Quantity(4), Assert.Single(session.CaptureCheckpoint().Value!.Economy!
            .Transport.Board.Jobs)!.Quantity);

        session.AdvanceTo(new(10_000));

        Assert.All(session.CaptureFactionPlanningRequests(), request =>
            Assert.Equal(PlanningRequestDisposition.Satisfied, request.Disposition));
        Assert.Equal(2, session.CaptureCheckpoint().Value!.Economy!.Transport.Board.Jobs.Count);
        Assert.Single(Assert.Single(session.CaptureFactionDisputes().Disputes).Decisions);
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(4, 3)]
    public void ScheduledSecondLegContinuesIdenticallyAfterRestoreWithDifferentWorkerBindings(int workers, int batchSize)
    {
        using GameSession serial = CreateFreighterDispute(essentialPatrol: true);
        serial.AdvanceTo(new(2_000));
        SaveJsonLimits limits = new(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.Parse("800e3528-0921-450d-8629-c7cbe234f475"),
            DateTimeOffset.UnixEpoch, "faction-planning-test");
        var first = SaveContentTestFixture.Encode(serial, metadata, limits);
        Assert.True(first.IsSuccess, first.Failure?.Message);
        var restored = SaveContentTestFixture.Restore(first.Value!, limits, serial,
            interactionExecution: new InteractionBatchExecution(workers, batchSize));
        Assert.True(restored.IsSuccess, restored.Failure?.Message);
        using GameSession partitioned = restored.Value!;

        serial.AdvanceTo(new(14_000));
        partitioned.AdvanceTo(new(14_000));

        var a = SaveContentTestFixture.Encode(serial, metadata, limits);
        var b = SaveContentTestFixture.Encode(partitioned, metadata, limits);
        Assert.True(a.IsSuccess, a.Failure?.Message);
        Assert.True(b.IsSuccess, b.Failure?.Message);
        Assert.Equal(a.Value!.Root.GetRawText(), b.Value!.Root.GetRawText());
        Assert.Equal(2, partitioned.CaptureCheckpoint().Value!.Economy!.Transport.Board.Jobs.Count);
        Assert.Single(Assert.Single(partitioned.CaptureFactionDisputes().Disputes).Decisions);
    }

    [Fact]
    public void AuthoredFactionGoalsGenerateLiveRequestsWithoutDuplicatingAdmittedOrders()
    {
        using GameSession session = CreateFreighterDispute(useGoals: true);
        Assert.Empty(session.CaptureFactionPlanningRequests());

        session.AdvanceTo(new(7_000));

        Assert.Equal(2, session.CaptureFactionGoals().Count);
        Assert.Equal(2, session.CaptureFactionPlanningRequests().Count);
        Assert.Equal(2, session.CaptureCheckpoint().Value!.Economy!.Transport.Board.Jobs.Count);
    }

    [Fact]
    public void InFlightRequestRevisionAdmitsOnlyTheStillUncoveredQuantity()
    {
        using GameSession session = CreateFreighterDispute();
        session.AdvanceTo(new(2_000));
        PlanningRequest current = session.CaptureFactionPlanningRequests()
            .Single(request => request.Role == CouncilRole.Industry);
        var terms = Assert.IsType<FreightPlanningTerms>(current.Terms) with { Quantity = new(8) };
        Assert.Throws<InvalidOperationException>(() => session.ApplyFactionPlanningChange(current.Faction,
            CouncilRole.Military, new PlanningRequestChange.Revise(current.Version, terms)));
        PlanningRequest revised = session.ApplyFactionPlanningChange(current.Faction,
            CouncilRole.Industry, new PlanningRequestChange.Revise(current.Version, terms));
        Assert.Equal(2UL, revised.Version.Revision);

        session.AdvanceTo(new(15_000));

        Assert.Equal(new[] { new Quantity(6), new Quantity(2) }, session.CaptureCheckpoint().Value!
            .Economy!.Transport.Board.Jobs.Where(job => job!.DestinationInventoryId == Shipyard).Select(job => job!.Quantity));
        Assert.Equal(PlanningRequestDisposition.Satisfied, session.CaptureFactionPlanningRequests()
            .Single(request => request.Version == revised.Version).Disposition);
    }

    [Fact]
    public void TheSameCouncilArbitratesStationStockAndOnlyAdmitsTheWinningProductionJob()
    {
        using GameSession session = CreateStockDispute();
        session.AdvanceTo(SimulationTime.Zero);

        GameSessionCheckpoint state = session.CaptureCheckpoint().Value!;
        ProductionLineCheckpoint defense = state.Economy!.Production.Lines.Single(line => line!.FacilityId == new FacilityId(1))!;
        ProductionLineCheckpoint industry = state.Economy.Production.Lines.Single(line => line!.FacilityId == new FacilityId(2))!;
        Assert.NotNull(defense.ActiveJobId);
        Assert.Null(industry.ActiveJobId);
        Assert.Equal(PlanningRequestDisposition.Deferred, session.CaptureFactionPlanningRequests()
            .Single(request => request.Role == CouncilRole.Industry).Disposition);

        session.AdvanceTo(new(10_000));

        Assert.Equal(PlanningRequestDisposition.Satisfied, session.CaptureFactionPlanningRequests()
            .Single(request => request.Role == CouncilRole.Military).Disposition);
    }

    private static GameSession CreateStockDispute()
    {
        PrincipalId faction = GameSessionTestFixture.Principal;
        SystemPosition position = GameSessionTestFixture.Position(0, 0);
        var navigation = new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1));
        var defense = new MaterialId(2);
        var controller = new MaterialId(3);
        var economy = new GameSessionEconomySetup(
            [new(Source, new(40), [new(Components, new(8))])],
            [new(new(1), Source, new(1), position), new(new(2), Source, new(2), position)],
            [new(new(1), new Recipe([new(Components, new(6))], defense, new(1), new(2)),
                new(1), Repeat: false, PlanningControlled: true),
             new(new(2), new Recipe([new(Components, new(5))], controller, new(1), new(2)),
                new(1), Repeat: false, PlanningControlled: true)],
            [], [], [], [], new HierarchicalLogisticsNavigation(new Dictionary<LocationId, SystemPosition>
            {
                [new(1)] = position,
                [new(2)] = position,
            }, navigation), new TransportTiming(SimulationDuration.Zero, new(2), new(2)),
            initialPlanningRequests:
            [
                new(faction, CouncilRole.Military, new(1), new ProductionPlanningTerms(new(1), defense, new(20_000)),
                    Outcomes: [new("defense", CouncilOutcomeTier.EssentialOperation)]),
                new(faction, CouncilRole.Industry, new(2), new ProductionPlanningTerms(new(2), controller, new(20_000)),
                    Outcomes: [new("controller", CouncilOutcomeTier.ExistingCommitment)]),
            ]);
        var setup = new GameSessionSetup([new StarSystem(GameSessionTestFixture.System, "System")], [],
            new ConnectorTopology([], []), [], economy, GameSessionTestFixture.Relationships,
            GameSessionTestFixture.RootSeed, 256, GameSessionTestFixture.Player);
        return new(setup, navigation);
    }

    private static GameSession CreateFreighterDispute(bool delegated = true, bool essentialPatrol = false,
        bool useGoals = false, ulong sourceProductionWork = 50_000)
    {
        PrincipalId faction = GameSessionTestFixture.Principal;
        SystemPosition position = GameSessionTestFixture.Position(0, 0);
        var navigation = new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1));
        SimulationTime cutoff = new(essentialPatrol ? 10_000UL : 20_000UL);
        var economy = new GameSessionEconomySetup(
            [new(Source, new(40), [new(Components, new(14))]), new(PatrolDepot, new(20), []),
                new(Shipyard, new(20), [])],
            [new(new(1), Source, new(1), position), new(new(2), PatrolDepot, new(2), position),
                new(new(3), Shipyard, new(3), position)],
            [new(new(1), new Recipe([], Components, new(1), new(sourceProductionWork)), new(1), Repeat: false)],
            [], [], [], [new(GameSessionTestFixture.Ship, new(1))],
            new HierarchicalLogisticsNavigation(new Dictionary<LocationId, SystemPosition>
            {
                [new(1)] = position, [new(2)] = position, [new(3)] = position,
            }, navigation),
            new TransportTiming(SimulationDuration.Zero, new(2), new(2)),
            initialPlanningRequests: useGoals ? [] :
            [
                new(faction, CouncilRole.Military, new(1),
                    new FreightPlanningTerms(PatrolDepot, new(2), Components, new(8), cutoff),
                    ReviewBy: new(40_000),
                    Outcomes: [new("patrol", essentialPatrol ? CouncilOutcomeTier.EssentialOperation
                        : CouncilOutcomeTier.StandingGoal, cutoff)],
                    Alternatives: essentialPatrol
                        ? [new FreightPlanningTerms(PatrolDepot, new(2), Components, new(4), cutoff)] : []),
                new(faction, CouncilRole.Industry, new(2),
                    new FreightPlanningTerms(Shipyard, new(3), Components, new(6), cutoff),
                    Outcomes: [new("committed-build", CouncilOutcomeTier.ExistingCommitment, cutoff)]),
            ],
            planningDelegations: delegated
                ? [new(faction, GameSessionTestFixture.Ship, new("faction-freighter"))] : [],
            planningGoals: useGoals ?
            [
                new(new(faction, PlanningGoalKind.PatrolCoverage, 1), CouncilOutcomeTier.StandingGoal,
                    0, new(8), new(8), new FreightPlanningTerms(PatrolDepot, new(2), Components, new(8), cutoff), new(1_000)),
                new(new(faction, PlanningGoalKind.ProductionShortfall, 2), CouncilOutcomeTier.ExistingCommitment,
                    0, new(6), new(6), new FreightPlanningTerms(Shipyard, new(3), Components, new(6), cutoff), new(1_000)),
            ] : []);
        var setup = new GameSessionSetup(
            [new StarSystem(GameSessionTestFixture.System, "System")],
            [new InitialShipSetup(GameSessionTestFixture.Entity, GameSessionTestFixture.Ship,
                GameSessionTestFixture.CargoInventory, faction, GameSessionTestFixture.Design, position,
                new ActorController(ActorControllerKind.Autonomous, new("faction-freighter")))],
            new ConnectorTopology([], []), [], economy, GameSessionTestFixture.Relationships,
            GameSessionTestFixture.RootSeed, 256, GameSessionTestFixture.Player);
        return new(setup, navigation);
    }
}
