using GalaxyCommand.Content;
using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class AutonomousCargoSaveContinuationTests
{
    private static readonly PhysicalDefinition Salvage = new(
        QualifiedContentKey.Create("test.cargo", "equipment", "salvage"), PhysicalHoldingKind.Discrete, new(3));
    private static readonly PhysicalDefinitionCatalog Definitions = new([Salvage]);
    private static readonly SaveJsonLimits Limits = new(4_194_304, 128, 16_384, 100_000);
    private static readonly GameSessionSaveMetadata Metadata = new(
        Guid.Parse("d4610723-b9bf-419a-a6d2-b5d825a1e64e"),
        new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), "autonomous-cargo-continuation");
    private static readonly ShipId Collector = new(3);

    [Fact]
    public void EncodedBudgetContinuationAdmitsTheSameFifthCandidate()
    {
        using GameSession original = CreatePagedSearch();
        EntityId expected = original.CaptureVisibleCargo().MaxBy(item => item.EntityId.Value)!.EntityId;
        original.AdvanceTo(SimulationTime.Zero);
        AutonomousCargoSelectionCheckpoint selection = SaveContentTestFixture.Capture(original).AutonomousCargoSelection!;
        AutonomousCargoShipCheckpoint search = Assert.IsType<AutonomousCargoShipCheckpoint>(Assert.Single(selection.Ships));
        Assert.Equal(Collector, search.Ship);
        Assert.Equal(AutonomousCargoWaitReason.Searching, search.Reason);
        Assert.Equal(4, search.Offset);
        Assert.Equal(new SimulationTime(1), search.ContinueAt);
        Assert.Equal(search.ContinueAt, selection.Wake!.Value.Timestamp);
        Assert.DoesNotContain(original.CommandRecords, record => record.Envelope.Command is CollectCargoObjectCommand);

        InertSaveDocument written = Encode(original);
        CheckpointResult<GameSession> restoration = SaveContentTestFixture.Restore(written, Limits, original,
            definitions: Definitions, interactionExecution: new(4, 1));
        Assert.True(restoration.IsSuccess, restoration.Failure?.Path + ": " + restoration.Failure?.Message);
        using GameSession restored = restoration.Value!;
        Assert.Equal(written.Root.GetRawText(), Encode(restored).Root.GetRawText());

        foreach (GameSession session in new[] { original, restored })
        {
            session.AdvanceTo(new(1));
            GameplayCommandRecord admitted = Assert.Single(session.CommandRecords,
                record => record.Envelope.Command is CollectCargoObjectCommand);
            Assert.Equal(CommandResultStatus.Accepted, admitted.Result.Status);
            Assert.Equal(expected, Assert.IsType<CollectCargoObjectCommand>(admitted.Envelope.Command).TargetEntityId);
            session.AdvanceTo(new(20_000));
            InventoryCheckpoint cargo = SaveContentTestFixture.Capture(session).Lifecycle.Inventories.Inventories
                .Single(inventory => inventory.Id == new InventoryId(Collector.Value));
            Assert.Single(cargo.DiscreteItems);
        }

        Assert.Equal(original.ReadFactsAfter(null, 256).Facts, restored.ReadFactsAfter(null, 256).Facts);
        Assert.Equal(Encode(original).Root.GetRawText(), Encode(restored).Root.GetRawText());
    }

    [Fact]
    public void EncodedAdmittedCargoRetainsItsOrderAndCollectionTimer()
    {
        using GameSession original = CreatePagedSearch();
        original.AdvanceTo(new(500));
        GameSessionCheckpoint before = SaveContentTestFixture.Capture(original);
        AutonomousCargoShipCheckpoint work = Assert.IsType<AutonomousCargoShipCheckpoint>(
            Assert.Single(before.AutonomousCargoSelection!.Ships));
        Assert.Equal(AutonomousCargoWaitReason.Collecting, work.Reason);
        CargoCollectionAttempt attempt = Assert.Single(before.CargoCollectionAttempts!.Attempts)!;
        Assert.Equal(attempt.OrderId, work.Commitment);

        CheckpointResult<GameSession> restoration = SaveContentTestFixture.Restore(Encode(original), Limits, original, definitions: Definitions);
        Assert.True(restoration.IsSuccess, restoration.Failure?.Message);
        using GameSession restored = restoration.Value!;
        Assert.Equal(attempt, Assert.Single(SaveContentTestFixture.Capture(restored).CargoCollectionAttempts!.Attempts));
        original.AdvanceTo(attempt.DueAt);
        restored.AdvanceTo(attempt.DueAt);

        Assert.Equal(original.ReadFactsAfter(null, 256).Facts, restored.ReadFactsAfter(null, 256).Facts);
        Assert.Equal(Encode(original).Root.GetRawText(), Encode(restored).Root.GetRawText());
    }

    /// <summary>Publishes four lower-identity objects whose approach cost exceeds their recovery value.</summary>
    private static GameSession CreatePagedSearch()
    {
        var policy = new CargoDispositionPolicy(QualifiedContentKey.Create("test.cargo", "cargo-policy", "pagination"),
            1, 1, 1, 1, [new(CargoLossCause.EntityDestruction, new(1, 2)),
                new(CargoLossCause.StorageModuleLoss, new(1, 2)), new(CargoLossCause.FunctionalEjection, new(1, 1))],
            4, 0, new(60_000), new(1000), new(15_000), new(100));
        var setup = new GameSessionSetup(
            [new StarSystem(GameSessionTestFixture.System, "System")],
            [Source(1, 40_000, 4), Source(2, 0, 1),
                new(new(Collector.Value), Collector, new(Collector.Value), GameSessionTestFixture.Principal,
                    Design(2, collection: true), GameSessionTestFixture.Position(0, 0),
                    new(ActorControllerKind.Autonomous, new CommandSourceId("collector")))],
            new ConnectorTopology([], []), [], null, GameSessionTestFixture.Relationships, GameSessionTestFixture.RootSeed,
            factRetentionCapacity: 256, playerCommandSource: GameSessionTestFixture.Player, cargoPolicy: policy);
        var session = new GameSession(setup, new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1)));
        EjectSource(session, 1, 40_000, policy);
        EjectSource(session, 2, 0, policy);
        return session;

        static ShipDesign Design(ulong id, bool collection = false) => new(
            new(id), "Fixture", new ConstructionRecipe([], new Work(1)), new(100), GameSessionTestFixture.ManeuverCapability,
            50_000, 5_000, autonomousCargoCollection: collection);

        static InitialShipSetup Source(ulong id, long x, int count) => new(
            new(id), new(id), new(id), GameSessionTestFixture.Principal, Design(1), GameSessionTestFixture.Position(x, 0),
            GameSessionTestFixture.PlayerController, cargo: Enumerable.Repeat(Salvage, count));
    }

    /// <summary>Uses the ordinary disposition owner to allocate real cargo identities before any autonomous search.</summary>
    private static void EjectSource(GameSession session, ulong id, long x, CargoDispositionPolicy policy)
    {
        SystemPosition origin = GameSessionTestFixture.Position(x, 0);
        var shipId = new ShipId(id);
        GameplayCommandRecord command = session.SubmitCommand(GameSessionTestFixture.Player,
            new MoveShipCommand(shipId, new NavigationDestination.Position(origin), OrderPlacement.ReplaceAll));
        Assert.Equal(CommandResultStatus.Accepted, command.Result.Status);
        var inventoryId = new InventoryId(id);
        InventoryCheckpoint inventory = SaveContentTestFixture.Capture(session).Lifecycle.Inventories.Inventories
            .Single(item => item.Id == inventoryId);
        CargoDispositionSelection[] contents = inventory.DiscreteItems.Select(item =>
            (CargoDispositionSelection)new CargoDispositionSelection.Discrete(item.DefinitionKey, item.Id)).ToArray();
        var request = new CargoDispositionRequest(new(new CargoDispositionTrigger.Command(command.Envelope.Sequence), new(id), 0),
            inventoryId, origin, CargoLossCause.FunctionalEjection, policy, contents, []);
        Assert.True(session.CommitCargoDisposition(request).WasApplied);
    }

    private static InertSaveDocument Encode(GameSession session)
    {
        CheckpointResult<InertSaveDocument> result = SaveContentTestFixture.Encode(session, Metadata, Limits, Definitions);
        Assert.True(result.IsSuccess, result.Failure?.Path + ": " + result.Failure?.Message);
        return result.Value!;
    }
}
