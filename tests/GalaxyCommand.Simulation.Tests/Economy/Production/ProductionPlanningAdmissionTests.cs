using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class ProductionPlanningAdmissionTests
{
    [Fact]
    public void IndividuallyFeasibleJobsCannotConsumeTheSameStationStock()
    {
        var fixture = new StockFixture();
        PlanningProductionRequest[] group = [fixture.Defense, fixture.Controller];

        Assert.True(fixture.Assess([fixture.Defense]).IsFeasible);
        Assert.True(fixture.Assess([fixture.Controller]).IsFeasible);
        Assert.False(fixture.Admit(group).IsFeasible);

        Assert.Equal(new Quantity(8), fixture.Inventory.Stored(fixture.Regulators));
        Assert.Equal(Quantity.Zero, fixture.Inventory.Reserved(fixture.Regulators));
        Assert.All(fixture.Lines.Values, line => Assert.Null(line.ActiveJob));
        Assert.Equal(1UL, fixture.ProductionIds.CaptureCheckpoint().NextValue);
        Assert.Equal(1UL, fixture.ReservationIds.CaptureCheckpoint().NextValue);
    }

    [Fact]
    public void AlternateFacilityCompletesBothJobsUsingTheSharedStock()
    {
        var fixture = new StockFixture();
        PlanningProductionAdmissionResult result = fixture.Admit([fixture.Alternate, fixture.Defense]);

        Assert.True(result.IsFeasible);
        Assert.Equal([fixture.Defense.FacilityId, fixture.Alternate.FacilityId],
            result.Completions.Select(completion => completion.FacilityId));
        Assert.Equal(Quantity.Zero, fixture.Inventory.Stored(fixture.Regulators));
        Assert.Equal(Quantity.Zero, fixture.Inventory.Stored(fixture.Substitute));
        Assert.Null(fixture.Lines[fixture.Controller.FacilityId].ActiveJob);
        foreach (ProductionCompletionProposal completion in result.Completions)
        {
            Assert.Equal(ScheduledEventDisposition.Applied, fixture.Lines[completion.FacilityId].CompleteScheduled(
                completion.JobId, completion.Generation, fixture.ProductionIds, fixture.Inventory,
                completion.Timestamp, out bool stored));
            Assert.True(stored);
        }

        Assert.Equal(new Quantity(1), fixture.Inventory.Stored(fixture.Defense.OutputMaterial));
        Assert.Equal(new Quantity(1), fixture.Inventory.Stored(fixture.Controller.OutputMaterial));
    }

    [Fact]
    public void ObsoleteAssessmentLeavesTheGroupUntouchedWhenAnotherOwnerClaimsStock()
    {
        var fixture = new StockFixture();
        PlanningProductionRequest[] group = [fixture.Defense, fixture.Alternate];
        Assert.True(fixture.Assess(group).IsFeasible);
        ReservationId otherClaim = fixture.ReservationIds.Allocate();
        fixture.Inventory.Reserve(otherClaim, fixture.Regulators, new Quantity(1),
            new ReservationOwner.ProductionJob(new ProductionJobId(900)));

        Assert.False(fixture.Admit(group).IsFeasible);

        Assert.Equal(new Quantity(8), fixture.Inventory.Stored(fixture.Regulators));
        Assert.Equal(new Quantity(1), fixture.Inventory.Reserved(fixture.Regulators));
        Assert.Equal(new Quantity(2), fixture.Inventory.Stored(fixture.Substitute));
        Assert.All(fixture.Lines.Values, line => Assert.Null(line.ActiveJob));
        Assert.Equal(2UL, fixture.ReservationIds.CaptureCheckpoint().NextValue);
    }

    [Fact]
    public void RejectsGroupIfOutputsCannotFitAfterInputsAreConsumed()
    {
        var fixture = new StockFixture(capacity: 10);
        fixture.Configure(fixture.Defense, new Work(2), [(fixture.Regulators, 6)], output: 7);

        PlanningProductionAdmissionResult result = fixture.Admit([fixture.Defense]);

        Assert.Equal(PlanningProductionFailure.OutputStorageUnavailable, result.Failure);
        Assert.Equal(new Quantity(8), fixture.Inventory.Stored(fixture.Regulators));
        Assert.Null(fixture.Lines[fixture.Defense.FacilityId].ActiveJob);
    }

    [Fact]
    public void RejectsUnconfiguredOutputOrBatchSmallerThanTheRequest()
    {
        var fixture = new StockFixture();
        PlanningProductionRequest undersized = fixture.Defense with { MinimumQuantity = new Quantity(2) };
        PlanningProductionRequest wrongOutput = fixture.Defense with { OutputMaterial = new MaterialId(5) };

        Assert.Equal(PlanningProductionFailure.RecipeUnavailable, fixture.Assess([undersized]).Failure);
        Assert.Equal(PlanningProductionFailure.RecipeUnavailable, fixture.Assess([wrongOutput]).Failure);
    }

    [Fact]
    public void IndividuallyValidFreightAndProductionAreRejectedWhenTheyOversubscribeStationStock()
    {
        var fixture = new StockFixture();
        (PlanningFreightAdmissionContext context, FactionFreightOption freight) = fixture.CreateFreight(3);
        PlanningProductionPreparation production = fixture.Prepare([fixture.Defense]);
        Assert.True(production.Assessment.IsFeasible);

        PlanningEconomyAdmissionResult result = PlanningEconomyAdmission.Admit(production, [freight], context);

        Assert.Equal(PlanningEconomyAdmissionFailure.JointClaimsUnavailable, result.Failure);
        Assert.Empty(context.Board.Jobs);
        Assert.Empty(context.Board.Demands);
        Assert.Null(fixture.Lines[fixture.Defense.FacilityId].ActiveJob);
        Assert.Equal(new Quantity(8), fixture.Inventory.Available(fixture.Regulators));
        Assert.Equal(1UL, fixture.ReservationIds.CaptureCheckpoint().NextValue);
    }

    [Fact]
    public void RejectingFreightAuthorityLeavesItsDependentProductionAndStockUntouched()
    {
        var fixture = new StockFixture();
        (PlanningFreightAdmissionContext context, FactionFreightOption freight) = fixture.CreateFreight(2);
        PlanningProductionPreparation production = fixture.Prepare([fixture.Defense]);

        PlanningEconomyAdmissionResult result = PlanningEconomyAdmission.Admit(production, [freight],
            context with { CanUseEndpoint = (_, _) => false });

        Assert.Equal(PlanningEconomyAdmissionFailure.FreightUnavailable, result.Failure);
        Assert.Empty(context.Board.Jobs);
        Assert.Empty(context.Board.Demands);
        Assert.Null(fixture.Lines[fixture.Defense.FacilityId].ActiveJob);
        Assert.Equal(new Quantity(8), fixture.Inventory.Available(fixture.Regulators));
        Assert.Equal(1UL, fixture.ProductionIds.CaptureCheckpoint().NextValue);
    }

    [Fact]
    public void ChangedRecipeInvalidatesThePreparedGroupBeforeFreightAdmission()
    {
        var fixture = new StockFixture();
        (PlanningFreightAdmissionContext context, FactionFreightOption freight) = fixture.CreateFreight(2);
        PlanningProductionPreparation production = fixture.Prepare([fixture.Defense]);
        fixture.SetRecipe(fixture.Defense, new Work(9), [(fixture.Regulators, 1)]);

        PlanningEconomyAdmissionResult result = PlanningEconomyAdmission.Admit(production, [freight], context);

        Assert.Equal(PlanningEconomyAdmissionFailure.ProductionUnavailable, result.Failure);
        Assert.Empty(context.Board.Jobs);
        Assert.Null(fixture.Lines[fixture.Defense.FacilityId].ActiveJob);
        Assert.Equal(new Quantity(8), fixture.Inventory.Available(fixture.Regulators));
    }

    [Fact]
    public void CompatibleProductionAndFreightCommitThroughBothOwners()
    {
        var fixture = new StockFixture();
        (PlanningFreightAdmissionContext context, FactionFreightOption freight) = fixture.CreateFreight(2);
        PlanningProductionPreparation production = fixture.Prepare([fixture.Defense]);

        PlanningEconomyAdmissionResult result = PlanningEconomyAdmission.Admit(production, [freight], context);

        Assert.True(result.IsFeasible);
        Assert.Equal(Assert.Single(result.Freight), Assert.Single(context.Board.Jobs).Id);
        Assert.Single(result.Production);
        Assert.Equal(ProductionJobStatus.Running, fixture.Lines[fixture.Defense.FacilityId].ActiveJob?.Status);
        Assert.Equal(new Quantity(2), fixture.Inventory.Stored(fixture.Regulators));
        Assert.Equal(new Quantity(2), fixture.Inventory.Reserved(fixture.Regulators));
        Assert.Equal(Quantity.Zero, fixture.Inventory.Available(fixture.Regulators));
    }

    private sealed class StockFixture
    {
        internal readonly MaterialId Regulators = new(1);
        internal readonly MaterialId Substitute = new(2);
        internal readonly PlanningProductionRequest Defense = new(new(1), new(3), new(2_000));
        internal readonly PlanningProductionRequest Controller = new(new(2), new(4), new(3_000));
        internal readonly PlanningProductionRequest Alternate = new(new(3), new(4), new(3_000));
        internal readonly Inventory Inventory;
        internal readonly InventoryRegistry Inventories = new();
        internal readonly ProductionIdSequences ProductionIds = new();
        internal readonly IdSequence<ReservationId> ReservationIds = new();
        internal readonly Dictionary<FacilityId, ProductionLine> Lines = [];
        private readonly Dictionary<FacilityId, Recipe> _recipes = [];

        internal StockFixture(ulong capacity = 30)
        {
            Inventory = new(new InventoryId(1), new Quantity(capacity));
            Inventories.Add(Inventory);
            Inventory.Add(Regulators, new Quantity(8));
            Inventory.Add(Substitute, new Quantity(2));
            Configure(Defense, new Work(2), [(Regulators, 6)]);
            Configure(Controller, new Work(3), [(Regulators, 5)]);
            Configure(Alternate, new Work(3), [(Regulators, 2), (Substitute, 2)]);
        }

        internal PlanningProductionAssessment Assess(PlanningProductionRequest[] group) =>
            ProductionPlanningAdmission.Assess(Lines, _recipes, Inventories, group, SimulationTime.Zero);

        internal PlanningProductionAdmissionResult Admit(PlanningProductionRequest[] group) =>
            ProductionPlanningAdmission.Admit(Lines, _recipes, Inventories, group, SimulationTime.Zero,
                ProductionIds, ReservationIds);

        internal PlanningProductionPreparation Prepare(PlanningProductionRequest[] group) =>
            ProductionPlanningAdmission.Prepare(Lines, _recipes, Inventories, group, SimulationTime.Zero,
                ProductionIds, ReservationIds);

        internal (PlanningFreightAdmissionContext, FactionFreightOption) CreateFreight(ulong amount)
        {
            var destination = new Inventory(new InventoryId(2), new Quantity(10));
            var cargo = new Inventory(new InventoryId(3), new Quantity(10));
            Inventories.Add(destination);
            Inventories.Add(cargo);
            var location = new LocationId(1);
            var navigation = new RouteGraph();
            navigation.AddLocation(location);
            var ships = new ShipRegistry();
            var ship = new ShipId(1);
            ships.AddFreighter(ship, location, cargo.Id);
            var board = new TransportBoard();
            var transportIds = new TransportIdSequences();
            board.PublishSupply(transportIds, Inventory.Id, location, Regulators, new Quantity(amount));
            var timing = new TransportTiming(SimulationDuration.Zero, new(1_000), new(1_000));
            var request = new FactionFreightRequest(destination.Id, location, Regulators, new Quantity(amount));
            FactionFreightOption option = Assert.Single(LogisticsSystem.AssessFactionFreight(board,
                [ships.GetFreighter(ship)!], Inventories, navigation, timing, request, SimulationTime.Zero).Options);
            return (new(board, transportIds, ReservationIds, ships, Inventories, navigation, timing,
                SimulationTime.Zero), option);
        }

        internal void Configure(PlanningProductionRequest request, Work work,
            (MaterialId MaterialId, ulong Quantity)[] inputs, ulong output = 1)
        {
            Lines[request.FacilityId] = new(request.FacilityId, Inventory.Id, new Throughput(1));
            SetRecipe(request, work, inputs, output);
        }

        internal void SetRecipe(PlanningProductionRequest request, Work work,
            (MaterialId MaterialId, ulong Quantity)[] inputs, ulong output = 1)
        {
            _recipes[request.FacilityId] = new(inputs.Select(input =>
                new KeyValuePair<MaterialId, Quantity>(input.MaterialId, new Quantity(input.Quantity))),
                request.OutputMaterial, new Quantity(output), work);
        }
    }
}
