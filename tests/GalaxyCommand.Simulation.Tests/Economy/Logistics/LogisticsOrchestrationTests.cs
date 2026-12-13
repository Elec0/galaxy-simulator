using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class LogisticsOrchestrationTests
{
    [Fact]
    public void FactionFreightQuotesCompetingDeliveriesAndReservesOnlyTheSelectedTrip()
    {
        LogisticsFixture fixture = CreateFixture();
        SupplyOfferId offer = fixture.PublishFirstSource();
        FactionFreightRequest patrol = fixture.FreightRequest(0, new SimulationTime(8));
        FactionFreightRequest industry = fixture.FreightRequest(1, new SimulationTime(8));

        FactionFreightOption patrolOption = Assert.Single(fixture.Assess(patrol).Options);
        FactionFreightOption industryOption = Assert.Single(fixture.Assess(industry).Options);

        Assert.Equal(patrolOption.ShipId, industryOption.ShipId);
        Assert.Equal(new SimulationTime(8), industryOption.DeliveredAt);
        Assert.Empty(fixture.Board.Demands);
        Assert.Empty(fixture.Board.Jobs);
        Assert.Equal(Quantity.Zero, fixture.Inventories.Get(fixture.SourceInventoryIds[0])!.Reserved(fixture.Material));

        TransportJobId selected = Assert.IsType<TransportJobId>(fixture.Admit(industryOption));
        TransportJob job = Assert.Single(fixture.Board.Jobs);
        Assert.Equal(selected, job.Id);
        Assert.Equal(offer, job.SupplyOfferId);
        Assert.Equal(industry.DestinationInventoryId, job.DestinationInventoryId);
        Assert.Equal(industry.Quantity, job.Quantity);
        Assert.Equal(job.Id, fixture.Ships.GetFreighter(job.ShipId)?.ActiveJobId);
        Assert.Null(fixture.Admit(patrolOption));
        Assert.Single(fixture.Board.Demands);
    }

    [Fact]
    public void FactionFreightRejectsStaleStockWithoutCreatingUncontrolledDemand()
    {
        LogisticsFixture fixture = CreateFixture();
        SupplyOfferId offer = fixture.PublishFirstSource();
        FactionFreightOption quoted = Assert.Single(fixture.Assess(fixture.FreightRequest(0)).Options);

        fixture.Inventories.Get(quoted.SourceInventoryId)!.RemoveAvailable(fixture.Material, new Quantity(1));

        Assert.Null(fixture.Admit(quoted));
        Assert.Empty(fixture.Board.Demands);
        Assert.Empty(fixture.Board.Jobs);
        Assert.Equal(new Quantity(4), fixture.Board.GetSupply(offer)?.Remaining);
    }

    [Fact]
    public void FactionFreightRejectsLateDeliveryAndDisallowedEndpoints()
    {
        LogisticsFixture fixture = CreateFixture();
        fixture.PublishFirstSource();
        Assert.Equal(FactionFreightBlocker.DeliveryWindow,
            fixture.Assess(fixture.FreightRequest(0, new SimulationTime(7))).Blocker);
        FactionFreightRequest request = fixture.FreightRequest(0);
        Assert.Equal(FactionFreightBlocker.AccessDenied,
            fixture.Assess(request, (_, inventory) => inventory != request.DestinationInventoryId).Blocker);
        Assert.Equal(FactionFreightBlocker.AccessDenied,
            fixture.Assess(request, (_, inventory) => inventory != fixture.SourceInventoryIds[0]).Blocker);
        FactionFreightOption quoted = Assert.Single(fixture.Assess(request).Options);
        Assert.Null(fixture.Admit(quoted, (_, _) => false));
        Assert.Empty(fixture.Board.Demands);
    }

    [Fact]
    public void FactionFreightReportsAnUnrepresentableDeliveryAtTheEndOfTheTimeline()
    {
        LogisticsFixture fixture = CreateFixture();
        fixture.PublishFirstSource();
        Freighter ship = fixture.Ships.GetFreighter(fixture.Ships.FreighterIds.First())!;

        FactionFreightAssessment assessment = fixture.AssessForShips(fixture.FreightRequest(0), [ship],
            now: new SimulationTime(ulong.MaxValue - 1));

        Assert.Equal(FactionFreightBlocker.DeliveryWindow, assessment.Blocker);
        Assert.Empty(assessment.Options);
    }

    [Fact]
    public void FreightQuoteBudgetRetainsOnlyTheVerifiedCanonicalPrefix()
    {
        LogisticsFixture fixture = CreateFixture();
        SupplyOfferId first = fixture.PublishFirstSource();
        fixture.Board.PublishSupply(fixture.TransportIds, fixture.SourceInventoryIds[1], fixture.Location, fixture.Material, new(4));
        Freighter[] ships = fixture.Ships.FreighterIds.Reverse().Select(id => fixture.Ships.GetFreighter(id)!).ToArray();
        int budget = 1;
        int accessChecks = 0;

        FactionFreightAssessment assessment = fixture.AssessForShips(fixture.FreightRequest(0), ships,
            access: (_, _) => { accessChecks++; return true; }, canSpendQuoteCheck: () => budget-- > 0);

        Assert.True(assessment.BudgetExhausted);
        Assert.Null(assessment.Blocker);
        FactionFreightOption assessed = Assert.Single(assessment.Options);
        Assert.Equal(ships[^1].ShipId, assessed.ShipId);
        Assert.Equal(first, assessed.OfferId);
        Assert.Equal(2, accessChecks);
        Assert.Empty(fixture.Board.Jobs);
    }

    [Fact]
    public void FinishingTheLastQuoteDoesNotReportBudgetExhaustion()
    {
        LogisticsFixture fixture = CreateFixture();
        Freighter ship = fixture.Ships.GetFreighter(fixture.Ships.FreighterIds.First())!;
        FactionFreightRequest request = fixture.FreightRequest(0);
        Assert.False(fixture.AssessForShips(request, [ship], canSpendQuoteCheck: () => false).BudgetExhausted);
        fixture.PublishFirstSource();
        int budget = 1;

        FactionFreightAssessment completed = fixture.AssessForShips(request, [ship], canSpendQuoteCheck: () => budget-- > 0);

        Assert.False(completed.BudgetExhausted);
        Assert.Single(completed.Options);
        Assert.Equal(0, budget);
    }

    [Fact]
    public void CancelledFactionFreightCannotBeAssignedByTheOrdinaryMarket()
    {
        LogisticsFixture fixture = CreateFixture();
        fixture.PublishFirstSource();
        FactionFreightOption quoted = Assert.Single(fixture.Assess(fixture.FreightRequest(0)).Options);
        TransportJobId selected = Assert.IsType<TransportJobId>(fixture.Admit(quoted));

        Assert.True(fixture.Board.CancelOrInterrupt(selected, fixture.Ships.GetFreighter(quoted.ShipId)!, fixture.Inventories));
        var logistics = new LogisticsSystem();
        LogisticsAssignmentReconciliationResult result = logistics.ReconcileAssignments(fixture.Board,
            fixture.TransportIds, fixture.ReservationIds, fixture.Ships, fixture.Inventories, fixture.Navigation, SimulationTime.Zero);

        Assert.Empty(result.Commit.Assignments);
        Assert.Equal(Quantity.Zero, fixture.Board.PendingDeliveryQuantity(quoted.Request.DestinationInventoryId, fixture.Material));
    }

    [Fact]
    public void FreightGroupRejectsAggregateStockAndShipOverbookingWithoutReservations()
    {
        LogisticsFixture fixture = CreateFixture();
        fixture.PublishFirstSource();
        Freighter[] ships = fixture.Ships.FreighterIds.Select(id => fixture.Ships.GetFreighter(id)!).ToArray();
        FactionFreightRequest request = fixture.FreightRequest(0) with { Quantity = new Quantity(3) };
        IReadOnlyList<FactionFreightOption> options = fixture.AssessForShips(request, ships).Options;
        Assert.Equal(2, options.Count);

        Assert.True(fixture.CanAdmitGroup([options[0]]));
        Assert.False(fixture.CanAdmitGroup([options[0], options[0]]));
        Assert.False(fixture.CanAdmitGroup(options));
        Assert.Empty(fixture.Board.Demands);
        Assert.Empty(fixture.Board.Jobs);
    }

    [Fact]
    public void FreightGroupRejectsAggregateDestinationCapacityAndAcceptsDistinctDestinations()
    {
        LogisticsFixture fixture = CreateFixture();
        SupplyOfferId first = fixture.PublishFirstSource();
        SupplyOfferId second = fixture.Board.PublishSupply(fixture.TransportIds, fixture.SourceInventoryIds[1],
            fixture.Location, fixture.Material, new Quantity(4));
        Freighter[] ships = fixture.Ships.FreighterIds.Select(id => fixture.Ships.GetFreighter(id)!).ToArray();
        FactionFreightRequest firstRequest = fixture.FreightRequest(0);
        fixture.Inventories.Get(firstRequest.DestinationInventoryId)!.Add(fixture.Material, new Quantity(1));
        IReadOnlyList<FactionFreightOption> sameDestination = fixture.AssessForShips(firstRequest, ships).Options;
        FactionFreightOption selectedFirst = Assert.Single(sameDestination,
            option => option.ShipId == ships[0].ShipId && option.OfferId == first);
        FactionFreightOption selectedSecond = Assert.Single(sameDestination,
            option => option.ShipId == ships[1].ShipId && option.OfferId == second);

        Assert.False(fixture.CanAdmitGroup([selectedFirst, selectedSecond]));
        FactionFreightOption independent = Assert.Single(fixture.AssessForShips(fixture.FreightRequest(1), [ships[1]]).Options,
            option => option.OfferId == second);
        Assert.True(fixture.CanAdmitGroup([selectedFirst, independent]));
        Assert.Empty(fixture.Board.Jobs);
    }

    [Fact]
    public void FreightGroupCountsAReservationAlreadyNeededByAnotherOwner()
    {
        LogisticsFixture fixture = CreateFixture();
        fixture.PublishFirstSource();
        FactionFreightOption option = Assert.Single(fixture.Assess(fixture.FreightRequest(0)).Options);
        fixture.ReservationIds.AdvancePast(new ReservationId(ulong.MaxValue - 1));

        Assert.True(fixture.CanAdmitGroup([option]));
        Assert.False(fixture.CanAdmitGroup([option], priorReservations: 1));
        Assert.Empty(fixture.Board.Jobs);
    }

    [Fact]
    public void PublicationEvaluationDoesNotAllocateMarketIdsOrMutateBoard()
    {
        LogisticsFixture fixture = CreateFixture();
        var system = new LogisticsSystem();
        LogisticsPublicationBatch batch = system.CreatePublicationBatch(
            [
                new LogisticsDemandPublicationRead(
                    fixture.DestinationInventoryIds[0],
                    fixture.Location,
                    fixture.Material,
                    new Quantity(6),
                    new Quantity(2),
                    new DemandPriority(1)),
            ],
            [
                new LogisticsSupplyPublicationRead(
                    fixture.SourceInventoryIds[0],
                    fixture.Location,
                    fixture.Material,
                    new Quantity(8),
                    new Quantity(3)),
            ]);

        LogisticsPublicationEvaluation evaluation =
            LogisticsSystem.EvaluatePublication(batch, SimulationTime.Zero);

        Assert.Single(evaluation.Demands);
        Assert.Single(evaluation.Supplies);
        Assert.Equal(new Quantity(4), evaluation.Demands[0].Quantity);
        Assert.Equal(new Quantity(5), evaluation.Supplies[0].Quantity);
        Assert.Null(fixture.Board.GetDemand(new DemandRequestId(1)));
        Assert.Null(fixture.Board.GetSupply(new SupplyOfferId(1)));

        LogisticsPublicationReconciliationResult reconciliation =
            system.ReconcilePublication(
            batch.Demands,
            batch.Supplies,
            fixture.Board,
            fixture.TransportIds,
            SimulationTime.Zero);

        Assert.Equal(1, reconciliation.Commit.PublishedDemandCount);
        Assert.Equal(1, reconciliation.Commit.PublishedSupplyCount);
        Assert.Equal(
            new Quantity(4),
            fixture.Board.GetDemand(new DemandRequestId(1))?.Remaining);
        Assert.Equal(
            new Quantity(5),
            fixture.Board.GetSupply(new SupplyOfferId(1))?.Remaining);
        Assert.Equal(3, reconciliation.Measurements.Count);
    }

    [Fact]
    public void ShipOrderedReducerUsesNextCandidateAfterPreferredMarketIsConsumed()
    {
        static IReadOnlyList<(ShipId ShipId, DemandRequestId DemandId)> Run(bool reverse)
        {
            LogisticsFixture fixture = CreateFixture();
            SupplyOfferId firstSupply = fixture.Board.PublishSupply(
                fixture.TransportIds,
                fixture.SourceInventoryIds[0],
                fixture.Location,
                fixture.Material,
                new Quantity(4));
            fixture.Board.PublishSupply(
                fixture.TransportIds,
                fixture.SourceInventoryIds[1],
                fixture.Location,
                fixture.Material,
                new Quantity(4));
            DemandRequestId preferredDemand = fixture.Board.PublishDemand(
                fixture.TransportIds,
                fixture.DestinationInventoryIds[0],
                fixture.Location,
                fixture.Material,
                new Quantity(4),
                new DemandPriority(2),
                SimulationTime.Zero);
            DemandRequestId fallbackDemand = fixture.Board.PublishDemand(
                fixture.TransportIds,
                fixture.DestinationInventoryIds[1],
                fixture.Location,
                fixture.Material,
                new Quantity(4),
                new DemandPriority(1),
                SimulationTime.Zero);
            Freighter[] freighters = fixture.Ships.FreighterIds
                .Select(shipId => Assert.IsType<Freighter>(
                    fixture.Ships.GetFreighter(shipId)))
                .ToArray();
            if (reverse)
            {
                Array.Reverse(freighters);
            }

            var system = new LogisticsSystem();
            LogisticsAssignmentBatch batch = system.CreateAssignmentBatch(
                fixture.Board,
                freighters,
                fixture.Inventories);
            LogisticsAssignmentEvaluation evaluation =
                LogisticsSystem.EvaluateAssignments(
                    batch,
                    fixture.Navigation,
                    SimulationTime.Zero);

            Assert.Equal(8, evaluation.Candidates.Count);
            Assert.All(freighters, freighter =>
                Assert.Null(freighter.ActiveJobId));
            Assert.Equal(
                Quantity.Zero,
                fixture.Inventories.Get(fixture.SourceInventoryIds[0])?
                    .Reserved(fixture.Material));

            LogisticsAssignmentCommitResult commit = system.CommitAssignments(
                evaluation,
                fixture.Board,
                fixture.TransportIds,
                fixture.ReservationIds,
                fixture.Ships,
                fixture.Inventories,
                SimulationTime.Zero);

            Assert.Equal(2, commit.Assignments.Count);
            LogisticsAssignmentCommit first = commit.Assignments[0];
            LogisticsAssignmentCommit second = commit.Assignments[1];
            TransportJob firstJob = Assert.IsType<TransportJob>(
                fixture.Board.GetJob(first.JobId));
            TransportJob secondJob = Assert.IsType<TransportJob>(
                fixture.Board.GetJob(second.JobId));
            Assert.True(first.ShipId.Value < second.ShipId.Value);
            Assert.Equal(preferredDemand, firstJob.DemandRequestId);
            Assert.Equal(firstSupply, firstJob.SupplyOfferId);
            Assert.Equal(fallbackDemand, secondJob.DemandRequestId);
            Assert.NotEqual(firstJob.SupplyOfferId, secondJob.SupplyOfferId);
            return commit.Assignments
                .Select(assignment =>
                {
                    TransportJob job = Assert.IsType<TransportJob>(
                        fixture.Board.GetJob(assignment.JobId));
                    return (assignment.ShipId, job.DemandRequestId);
                })
                .ToArray();
        }

        Assert.Equal(Run(reverse: false), Run(reverse: true));
    }

    private static LogisticsFixture CreateFixture()
    {
        LocationId location = new IdSequence<LocationId>().Allocate();
        var navigation = new RouteGraph();
        navigation.AddLocation(location);

        var inventoryIds = new IdSequence<InventoryId>();
        InventoryId[] sourceInventoryIds =
            [inventoryIds.Allocate(), inventoryIds.Allocate()];
        InventoryId[] destinationInventoryIds =
            [inventoryIds.Allocate(), inventoryIds.Allocate()];
        InventoryId[] cargoInventoryIds =
            [inventoryIds.Allocate(), inventoryIds.Allocate()];
        MaterialId material = new IdSequence<MaterialId>().Allocate();
        var inventories = new InventoryRegistry();
        foreach (InventoryId sourceId in sourceInventoryIds)
        {
            var source = new Inventory(sourceId, new Quantity(8));
            source.Add(material, new Quantity(4));
            inventories.Add(source);
        }

        foreach (InventoryId destinationId in destinationInventoryIds)
        {
            inventories.Add(new Inventory(destinationId, new Quantity(8)));
        }

        foreach (InventoryId cargoId in cargoInventoryIds)
        {
            inventories.Add(new Inventory(cargoId, new Quantity(4)));
        }

        var organizationIds = new IdSequence<OrganizationId>();
        OrganizationId organizationId = organizationIds.Allocate();
        var designIds = new IdSequence<ConstructionDesignId>();
        ConstructionDesignId designId = designIds.Allocate();
        var shipIds = new IdSequence<ShipId>();
        var ships = new ShipRegistry();
        foreach (InventoryId cargoId in cargoInventoryIds)
        {
            ShipId shipId = shipIds.Allocate();
            ships.AddFreighter(new Ship(
                shipId,
                organizationId,
                designId,
                location,
                cargoId));
        }

        return new LogisticsFixture(
            new TransportBoard(),
            new TransportIdSequences(),
            new IdSequence<ReservationId>(),
            inventories,
            navigation,
            ships,
            location,
            material,
            sourceInventoryIds,
            destinationInventoryIds);
    }

    private sealed record LogisticsFixture(
        TransportBoard Board,
        TransportIdSequences TransportIds,
        IdSequence<ReservationId> ReservationIds,
        InventoryRegistry Inventories,
        RouteGraph Navigation,
        ShipRegistry Ships,
        LocationId Location,
        MaterialId Material,
        IReadOnlyList<InventoryId> SourceInventoryIds,
        IReadOnlyList<InventoryId> DestinationInventoryIds)
    {
        private static readonly TransportTiming FreightTiming = new(SimulationDuration.Zero, new(1_000), new(1_000));

        internal SupplyOfferId PublishFirstSource() =>
            Board.PublishSupply(TransportIds, SourceInventoryIds[0], Location, Material, new Quantity(4));

        internal FactionFreightRequest FreightRequest(int destination, SimulationTime? latest = null) =>
            new(DestinationInventoryIds[destination], Location, Material, new Quantity(4), latest);

        internal FactionFreightAssessment Assess(FactionFreightRequest request, Func<ShipId, InventoryId, bool>? access = null) =>
            AssessForShips(request, [Ships.GetFreighter(Ships.FreighterIds.First())!], access);

        internal FactionFreightAssessment AssessForShips(FactionFreightRequest request, IReadOnlyList<Freighter> freighters,
            Func<ShipId, InventoryId, bool>? access = null, SimulationTime now = default, Func<bool>? canSpendQuoteCheck = null) =>
            LogisticsSystem.AssessFactionFreight(Board, freighters, Inventories, Navigation, FreightTiming, request,
                now, access, canSpendQuoteCheck);

        internal bool CanAdmitGroup(IReadOnlyList<FactionFreightOption> selections, ulong priorReservations = 0) =>
            LogisticsSystem.CanAdmitFactionFreightGroup(selections, Board, TransportIds, ReservationIds, Ships, Inventories,
                Navigation, FreightTiming, SimulationTime.Zero, priorReservationCount: priorReservations);

        internal TransportJobId? Admit(FactionFreightOption option, Func<ShipId, InventoryId, bool>? access = null) =>
            LogisticsSystem.TryAdmitFactionFreight(option, Board, TransportIds, ReservationIds, Ships, Inventories,
                Navigation, FreightTiming, SimulationTime.Zero, access);
    }
}
