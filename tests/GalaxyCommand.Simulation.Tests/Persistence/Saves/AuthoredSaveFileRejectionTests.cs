using System.Text.Json.Nodes;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

public sealed class AuthoredSaveFileRejectionTests : IDisposable
{
    private const string Slot = "campaign";
    private static readonly PackageId Preview = PackageId.Create("galaxy-command.preview");
    private static readonly PackageId Companion = PackageId.Create("save-verification.companion");
    private static readonly SaveJsonLimits Limits = new(16_777_216, 128, 65_536, 100_000);
    private readonly string _directory = Directory.CreateTempSubdirectory("galaxy-save-file-rejection-").FullName;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FileStoreRejectsMalformedOrSupersededDevelopmentSaveWithoutRewritingIt(bool supersededSchema)
    {
        var (store, _, _) = CommitAuthoredSave();
        string path = Path.Combine(_directory, "saves", Slot + ".json");
        if (supersededSchema)
        {
            JsonObject root = ReadObject(path);
            root["schemaVersion"] = SaveFormat.CurrentSchemaVersion - 1;
            File.WriteAllText(path, root.ToJsonString());
        }
        else
        {
            File.WriteAllText(path, "{");
        }
        byte[] before = File.ReadAllBytes(path);

        SaveReadResult rejected = store.Load(Slot, SaveFileSelection.Primary);

        Assert.Null(rejected.Document);
        Assert.Equal(supersededSchema ? SaveFormatFailureKind.UnsupportedSchemaVersion : SaveFormatFailureKind.InvalidJson,
            rejected.Failure!.Kind);
        if (supersededSchema) Assert.Equal("$.schemaVersion", rejected.Failure.Path);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!)));
    }

    [Theory]
    [InlineData(DefinitionEdit.Duplicate, "$.compatibility.content.packages", "More than one definition")]
    [InlineData(DefinitionEdit.Remove, "$.compatibility.content.definitions", "is missing")]
    [InlineData(DefinitionEdit.ChangeGameplay, "$.compatibility.content.definitions", "has changed gameplay content")]
    public void AuthoredSaveFileRejectsIncompatibleCatalogsDeterministically(DefinitionEdit edit, string failurePath, string message)
    {
        var (store, preview, companion) = CommitAuthoredSave();
        EditPackage(preview, edit);
        string path = Path.Combine(_directory, "saves", Slot + ".json");
        byte[] before = File.ReadAllBytes(path);
        SaveReadResult read = store.Load(Slot, SaveFileSelection.Primary);
        Assert.True(read.IsSuccess, read.Failure?.Message);

        CheckpointResult<GameSession> serial = GameSessionSaveCodec.RestoreFromPackages(read.Document!, Limits,
            new Dictionary<PackageId, string> { [Preview] = preview, [Companion] = companion }, maximumDegreeOfParallelism: 1);
        CheckpointResult<GameSession> parallel = GameSessionSaveCodec.RestoreFromPackages(read.Document!, Limits,
            new Dictionary<PackageId, string> { [Companion] = companion, [Preview] = preview }, maximumDegreeOfParallelism: 4);

        Assert.Null(serial.Value);
        Assert.Null(parallel.Value);
        Assert.Equal(CheckpointFailureKind.IncompatibleContent, serial.Failure!.Kind);
        Assert.Equal(failurePath, serial.Failure.Path);
        Assert.Contains(message, serial.Failure.Message, StringComparison.Ordinal);
        Assert.Contains("preview-courier", serial.Failure.Message, StringComparison.Ordinal);
        Assert.Equal(serial.Failure, parallel.Failure);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    public enum DefinitionEdit { Duplicate, Remove, ChangeGameplay }

    /// <summary>Commits a real preview checkpoint with two selected packages to exercise package-level concurrency.</summary>
    private (SaveFileStore Store, string PreviewDirectory, string CompanionDirectory) CommitAuthoredSave()
    {
        string preview = SaveContentTestFixture.CopyPreviewPackage(Path.Combine(_directory, Preview.Value));

        string companion = Directory.CreateDirectory(Path.Combine(_directory, Companion.Value)).FullName;
        File.WriteAllText(Path.Combine(companion, "package.json"),
            $$"""{"format":"galaxy-command-content-package","schemaVersion":1,"packageId":"{{Companion.Value}}","dependencies":[],"documents":[]}""");
        StaticNewGameLoadResult loaded = StaticNewGameLoader.Load([preview, companion], Preview,
            LocalContentId.Create("visual-preview"), GameSessionTestFixture.RootSeed, 2048, 1);
        Assert.True(loaded.IsSuccess, string.Join(Environment.NewLine, loaded.Diagnostics));
        GameSessionSetup setup = loaded.Setup!;
        using var original = new GameSession(setup,
            new HierarchicalNavigationPlanner(setup.ConnectorTopology, new ChebyshevLocalTravelTimeEstimator(10)));
        CheckpointResult<InertSaveDocument> encoded = GameSessionSaveCodec.Encode(SaveContentTestFixture.Capture(original),
            new(Guid.Empty, DateTimeOffset.UnixEpoch, "save-file-rejection-test"), Limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Path + ": " + encoded.Failure?.Message);
        var store = new SaveFileStore(Path.Combine(_directory, "saves"), Limits,
            new SaveMigrationRegistry(SaveFormat.CurrentSchemaVersion, []));
        SaveWriteResult written = store.Commit(Slot, encoded.Value!);
        Assert.True(written.IsSuccess, written.Failure?.Message);
        return (store, preview, companion);
    }

    /// <summary>Modifies package files only after the save has recorded the original gameplay fingerprint.</summary>
    private static void EditPackage(string package, DefinitionEdit edit)
    {
        string definitionsPath = Path.Combine(package, "definitions.json");
        JsonObject document = ReadObject(definitionsPath);
        JsonArray definitions = document["definitions"]!.AsArray();
        JsonNode ship = definitions.Single(item => item!["id"]!.GetValue<string>() == "preview-courier")!;
        switch (edit)
        {
            case DefinitionEdit.Duplicate:
                const string collisionName = "collision.json";
                document["definitions"] = new JsonArray(ship.DeepClone());
                File.WriteAllText(Path.Combine(package, collisionName), document.ToJsonString());
                string manifestPath = Path.Combine(package, "package.json");
                JsonObject manifest = ReadObject(manifestPath);
                manifest["documents"]!.AsArray().Add(new JsonObject { ["path"] = collisionName, ["kind"] = "definitions" });
                File.WriteAllText(manifestPath, manifest.ToJsonString());
                return;
            case DefinitionEdit.Remove:
                definitions.Remove(ship);
                break;
            case DefinitionEdit.ChangeGameplay:
                ship["values"]!["baseMassKilograms"] = 20_000;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(edit));
        }
        File.WriteAllText(definitionsPath, document.ToJsonString());
    }

    private static JsonObject ReadObject(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();
}
