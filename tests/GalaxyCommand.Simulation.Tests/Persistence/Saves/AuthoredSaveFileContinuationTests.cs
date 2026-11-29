using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

public sealed class AuthoredSaveFileContinuationTests
{
    private static readonly PackageId Preview = PackageId.Create("galaxy-command.preview");
    private static readonly SaveJsonLimits Limits = new(16_777_216, 128, 65_536, 100_000);
    private static readonly GameSessionSaveMetadata Metadata =
        new(Guid.Empty, DateTimeOffset.UnixEpoch, "authored-file-continuation-test");

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void RelocatedAuthoredPackageRestoresActiveReplacementManeuverFromSaveFile(int workers)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("galaxy-authored-file-continuation-");
        try
        {
            string package = SaveContentTestFixture.CopyPreviewPackage(Path.Combine(root.FullName, "installed"));
            StaticNewGameLoadResult loaded = StaticNewGameLoader.Load([package], Preview,
                LocalContentId.Create("visual-preview"), GameSessionTestFixture.RootSeed, 2048, 1);
            Assert.True(loaded.IsSuccess, string.Join(Environment.NewLine, loaded.Diagnostics));
            GameSessionSetup setup = loaded.Setup!;
            using var original = new GameSession(setup, new HierarchicalNavigationPlanner(setup.ConnectorTopology,
                new ChebyshevLocalTravelTimeEstimator(10)));
            InitialShipSetup courier = Assert.Single(setup.Ships,
                ship => ship.Position.SystemId == setup.AuthoredSaveContent!.Systems["aster"]);
            long x = courier.Position.Position.X.Units;
            long y = courier.Position.Position.Y.Units;
            SystemPosition first = new(courier.Position.SystemId, new(new(x + 100_000), new(y)));
            SystemPosition replacement = new(courier.Position.SystemId, new(new(x), new(y + 10_000)));

            Move(original, setup.PlayerCommandSource, courier.Id, first);
            original.AdvanceTo(new(1_000));
            Move(original, setup.PlayerCommandSource, courier.Id, replacement);
            original.AdvanceTo(new(1_100));
            GameSessionCheckpoint capture = SaveContentTestFixture.Capture(original);
            var active = Assert.IsType<ShipSpatialStateCheckpoint.AnalyticManeuver>(
                Assert.Single(capture.Movement.Actors, actor => actor.ShipId == courier.Id).State);
            Assert.IsType<ExecutableManeuverPayload.MovingCourseTurn>(active.Plan.CaptureCheckpoint().Payload);
            Assert.NotEqual(ShipVelocity.Zero, Ship(original, courier.Id).Velocity);

            InertSaveDocument saved = Encode(original);
            var store = new SaveFileStore(Path.Combine(root.FullName, "saves"), Limits,
                new SaveMigrationRegistry(SaveFormat.CurrentSchemaVersion, []), new PhysicalSaveFileSystem());
            SaveWriteResult write = store.Commit("campaign", saved);
            Assert.True(write.IsSuccess, write.Failure?.Message);
            string relocated = Path.Combine(root.FullName, "relocated");
            Directory.Move(package, relocated);

            SaveReadResult read = store.Load("campaign", SaveFileSelection.Primary);
            Assert.True(read.IsSuccess, read.Failure?.Message);
            CheckpointResult<GameSession> admission = GameSessionSaveCodec.RestoreFromPackages(read.Document!, Limits,
                new Dictionary<PackageId, string> { [Preview] = relocated }, maximumDegreeOfParallelism: workers,
                interactionExecution: new InteractionBatchExecution(workers, 2));
            Assert.True(admission.IsSuccess, admission.Failure?.Path + ": " + admission.Failure?.Message);
            using GameSession restored = admission.Value!;
            Assert.Equal(saved.Root.GetRawText(), Encode(restored).Root.GetRawText());

            foreach (ulong time in new[] { 1_237UL, 2_871UL, 5_417UL, 8_743UL })
            {
                original.AdvanceTo(new(time));
                restored.AdvanceTo(new(time));
                Assert.Equal(Ship(original, courier.Id).Position, Ship(restored, courier.Id).Position);
                Assert.Equal(Ship(original, courier.Id).Heading, Ship(restored, courier.Id).Heading);
                Assert.Equal(Ship(original, courier.Id).Velocity, Ship(restored, courier.Id).Velocity);
            }

            GameSessionTestFixture.AdvanceUntilOrderTerminal(original, courier.Id);
            GameSessionTestFixture.AdvanceUntilOrderTerminal(restored, courier.Id);
            Assert.Equal(ShipOrderStatus.Completed, Ship(restored, courier.Id).CurrentOrder!.Status);
            Assert.Equal(Ship(original, courier.Id).Position, Ship(restored, courier.Id).Position);
            Assert.Equal(Encode(original).Root.GetRawText(), Encode(restored).Root.GetRawText());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static void Move(GameSession session, CommandSource source, ShipId ship, SystemPosition destination) =>
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(source,
            new MoveShipCommand(ship, new NavigationDestination.Position(destination), OrderPlacement.ReplaceAll)).Result.Status);

    private static GameShipSnapshot Ship(GameSession session, ShipId id) =>
        Assert.Single(session.CaptureSnapshot().Ships, ship => ship.Id == id);

    private static InertSaveDocument Encode(GameSession session)
    {
        CheckpointResult<InertSaveDocument> result =
            GameSessionSaveCodec.Encode(SaveContentTestFixture.Capture(session), Metadata, Limits);
        Assert.True(result.IsSuccess, result.Failure?.Path + ": " + result.Failure?.Message);
        return result.Value!;
    }
}
