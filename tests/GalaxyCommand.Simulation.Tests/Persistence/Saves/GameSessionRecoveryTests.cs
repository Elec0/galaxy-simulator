using System.Text.Json.Nodes;
using GalaxyCommand.Content;
using static GalaxyCommand.Simulation.Tests.GameSessionInteractionRuntimeTests;
using static GalaxyCommand.Simulation.Tests.SaveFileStoreTests;

namespace GalaxyCommand.Simulation.Tests;

public sealed class GameSessionRecoveryTests : IDisposable
{
    private const string Slot = "campaign";
    private static readonly PackageId Preview = PackageId.Create("galaxy-command.preview");
    private static readonly SaveJsonLimits Limits = new(16_777_216, 128, 65_536, 100_000);
    private static readonly GameSessionSaveMetadata Metadata =
        new(Guid.Empty, DateTimeOffset.UnixEpoch, "session-recovery-test");
    private readonly string _directory = Directory.CreateTempSubdirectory("galaxy-session-recovery-").FullName;
    private string Package => Path.Combine(_directory, "preview");
    private string Saves => Path.Combine(_directory, "saves");
    private string Primary => Path.Combine(Saves, Slot + ".json");
    private string Backup => Path.Combine(Saves, Slot + ".backup.json");

    /// <summary>Proves both explicit backup admission and independent rejection of an invalid backup.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidPrimaryCheckpointRequiresExplicitAndFullyValidatedBackup(bool invalidBackup)
    {
        SaveContentTestFixture.CopyPreviewPackage(Package);
        using GameSession live = CreateSession();
        live.AdvanceTo(new(100));
        InertSaveDocument expectedBackup = Encode(live);
        SaveFileStore store = CreateStore();
        Assert.True(store.Commit(Slot, expectedBackup).IsSuccess);
        live.AdvanceTo(new(200));
        Assert.True(store.Commit(Slot, Encode(live)).IsSuccess);
        InvalidateActorControl(Primary);
        if (invalidBackup)
            InvalidateActorControl(Backup);
        byte[] primaryBefore = File.ReadAllBytes(Primary);
        byte[] backupBefore = File.ReadAllBytes(Backup);

        AssertInvalidCheckpoint(Restore(store, SaveFileSelection.Primary));

        CheckpointResult<GameSession> backup = Restore(store, SaveFileSelection.Backup);
        if (invalidBackup)
        {
            AssertInvalidCheckpoint(backup);
        }
        else
        {
            using GameSession restored = Assert.IsType<GameSession>(backup.Value);
            Assert.Equal(expectedBackup.Root.GetRawText(), Encode(restored).Root.GetRawText());
        }

        Assert.Equal(primaryBefore, File.ReadAllBytes(Primary));
        Assert.Equal(backupBefore, File.ReadAllBytes(Backup));
    }

    /// <summary>Verifies that an explicit retry reads the repaired content and admits the original save.</summary>
    [Fact]
    public void ContentFailurePreservesSaveAndExplicitRetryLoadsRepairedPackage()
    {
        SaveContentTestFixture.CopyPreviewPackage(Package);
        using GameSession live = CreateSession();
        live.AdvanceTo(new(100));
        InertSaveDocument expected = Encode(live);
        SaveFileStore store = CreateStore();
        Assert.True(store.Commit(Slot, expected).IsSuccess);
        byte[] committed = File.ReadAllBytes(Primary);
        string definitionsPath = Path.Combine(Package, "definitions.json");
        byte[] definitions = File.ReadAllBytes(definitionsPath);
        File.WriteAllText(definitionsPath, "{");

        CheckpointResult<GameSession> failed = Restore(store, SaveFileSelection.Primary);
        Assert.Null(failed.Value);
        Assert.Equal(CheckpointFailureKind.IncompatibleContent, failed.Failure!.Kind);
        Assert.Equal(committed, File.ReadAllBytes(Primary));

        File.WriteAllBytes(definitionsPath, definitions);
        using GameSession restored = Assert.IsType<GameSession>(Restore(store, SaveFileSelection.Primary).Value);
        Assert.Equal(expected.Root.GetRawText(), Encode(restored).Root.GetRawText());
        Assert.Equal(committed, File.ReadAllBytes(Primary));
    }

    /// <summary>Injects a failed background-style save write while the authoritative session remains healthy.</summary>
    [Fact]
    public void FailedSaveWritePreservesCommittedFilesAndHealthyPlay()
    {
        SaveContentTestFixture.CopyPreviewPackage(Package);
        using GameSession live = CreateSession();
        SaveFileStore store = CreateStore();
        Assert.True(store.Commit(Slot, Encode(live)).IsSuccess);
        live.AdvanceTo(new(100));
        Assert.True(store.Commit(Slot, Encode(live)).IsSuccess);
        byte[] primaryBefore = File.ReadAllBytes(Primary);
        byte[] backupBefore = File.ReadAllBytes(Backup);
        using GameSession control = Assert.IsType<GameSession>(Restore(store, SaveFileSelection.Primary).Value);
        live.AdvanceTo(new(200));
        SaveFileStore failingStore = CreateStore(new FaultInjectingFileSystem(SaveFailurePoint.Publish));

        SaveWriteResult failed = failingStore.Commit(Slot, Encode(live));

        Assert.Equal(SaveFormatFailureKind.StorageAccess, failed.Failure!.Kind);
        Assert.Equal(primaryBefore, File.ReadAllBytes(Primary));
        Assert.Equal(backupBefore, File.ReadAllBytes(Backup));
        Assert.True(live.IsHealthy);
        live.AdvanceTo(new(300));
        control.AdvanceTo(new(300));
        Assert.Equal(Encode(control).Root.GetRawText(), Encode(live).Root.GetRawText());
    }

    /// <summary>Proves that a commit failure blocks further mutation and save capture while the prior save can continue.</summary>
    [Fact]
    public void FailedLiveCommitBlocksCaptureAndPreviousSaveRestoresFreshSession()
    {
        SaveContentTestFixture.CopyPreviewPackage(Package);
        // Put both authored ships in contact so the failure is raised by effect commit.
        string scenarioPath = Path.Combine(Package, "visual-preview.json");
        JsonObject scenario = ReadObject(scenarioPath);
        JsonArray ships = scenario["values"]!["ships"]!.AsArray();
        ships[1]!["system"] = ships[0]!["system"]!.DeepClone();
        ships[1]!["x"] = ships[0]!["x"]!.DeepClone();
        ships[1]!["y"] = ships[0]!["y"]!.DeepClone();
        File.WriteAllText(scenarioPath, scenario.ToJsonString());
        using GameSession live = CreateSession();
        using GameSession control = CreateSession();
        SaveFileStore store = CreateStore();
        Assert.True(store.Commit(Slot, Encode(live)).IsSuccess);
        byte[] committed = File.ReadAllBytes(Primary);
        GameShipSnapshot[] pair = live.CaptureSnapshot().Ships.ToArray();

        InteractionInterestOwner owner = live.RegisterSpatialInteractionDomain("test");
        owner.Register("contact", pair[0].Id, pair[1].Id, 0);
        live.BindSpatialInteractionDomain("test", new FailingCommitDomain());

        var error = Assert.Throws<InvalidOperationException>(() => live.AdvanceTo(SimulationTime.Zero));
        Assert.Equal("Domain commit failed.", error.Message);
        Assert.False(live.IsHealthy);
        CheckpointResult<GameSessionCheckpoint> capture = live.CaptureCheckpoint();
        Assert.False(capture.IsSuccess);
        Assert.Null(capture.Value);
        Assert.Throws<InvalidOperationException>(() => live.AdvanceTo(new(1)));
        Assert.Throws<InvalidOperationException>(() => live.SubmitCommand(GameSessionTestFixture.Player,
            new MoveShipCommand(pair[0].Id, GameSessionTestFixture.Destination(100, 0), OrderPlacement.ReplaceAll)));
        Assert.Equal(Primary, Assert.Single(Directory.GetFiles(Saves)));
        Assert.Equal(committed, File.ReadAllBytes(Primary));

        using GameSession restored = Assert.IsType<GameSession>(Restore(store, SaveFileSelection.Primary).Value);
        Assert.True(restored.IsHealthy);
        control.AdvanceTo(new(300));
        restored.AdvanceTo(new(300));
        Assert.Equal(Encode(control).Root.GetRawText(), Encode(restored).Root.GetRawText());
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private GameSession CreateSession()
    {
        StaticNewGameLoadResult loaded = StaticNewGameLoader.Load([Package], Preview,
            LocalContentId.Create("visual-preview"), GameSessionTestFixture.RootSeed, 2048, 1);
        Assert.True(loaded.IsSuccess, string.Join(Environment.NewLine, loaded.Diagnostics));
        GameSessionSetup setup = loaded.Setup!;
        return new GameSession(setup, new HierarchicalNavigationPlanner(setup.ConnectorTopology,
            new ChebyshevLocalTravelTimeEstimator(10)));
    }

    private SaveFileStore CreateStore(ISaveFileSystem? fileSystem = null) =>
        new(Saves, Limits, new SaveMigrationRegistry(SaveFormat.CurrentSchemaVersion, []), fileSystem);

    private CheckpointResult<GameSession> Restore(SaveFileStore store, SaveFileSelection selection)
    {
        SaveReadResult read = store.Load(Slot, selection);
        Assert.True(read.IsSuccess, read.Failure?.Message);
        return GameSessionSaveCodec.RestoreFromPackages(read.Document!, Limits,
            new Dictionary<PackageId, string> { [Preview] = Package });
    }

    private static InertSaveDocument Encode(GameSession session)
    {
        CheckpointResult<InertSaveDocument> saved = SaveContentTestFixture.Encode(session, Metadata, Limits);
        Assert.True(saved.IsSuccess, saved.Failure?.Path + ": " + saved.Failure?.Message);
        return saved.Value!;
    }

    private static void InvalidateActorControl(string path)
    {
        JsonObject root = ReadObject(path);
        root["checkpoint"]!["control"]!["actors"] = new JsonArray();
        File.WriteAllText(path, root.ToJsonString());
    }

    private static void AssertInvalidCheckpoint(CheckpointResult<GameSession> rejected)
    {
        Assert.Null(rejected.Value);
        Assert.Equal(CheckpointFailureKind.InvalidCheckpoint, rejected.Failure!.Kind);
        Assert.Equal("$.checkpoint.control.actors", rejected.Failure.Path);
    }

    private static JsonObject ReadObject(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();
}
