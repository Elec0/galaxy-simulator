using System.Text.Json;
using System.Text.Json.Nodes;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

public sealed class SavePackageAdmissionTests : IDisposable
{
    private static readonly PackageId Preview = PackageId.Create("galaxy-command.preview");
    private static readonly PackageId NewlyEnabled = PackageId.Create("newly-enabled");
    private static readonly SaveJsonLimits Limits = new(16_777_216, 128, 65_536, 100_000);
    private readonly string _root = Directory.CreateTempSubdirectory("galaxy-save-admission-").FullName;

    [Fact]
    public void RestoreUsesSavedPackagesAndCheckpointWithoutStartingScenario()
    {
        string package = CopyPreviewPackage();
        using GameSession original = StartPreview(package);
        StationSnapshot station = original.CaptureSnapshot().Stations[0];
        var definition = QualifiedContentKey.Create(Preview.Value, "dialogue", "station-greeting");
        GameplayCommandRecord start = original.SubmitCommand(
            new CommandSource(CommandSourceKind.Player, new CommandSourceId("preview-player")),
            new StartDialogueCommand(definition, [new("station", new DialogueParticipant.Station(station.Id))]));
        Assert.Equal(CommandResultStatus.Accepted, start.Result.Status);
        InertSaveDocument document = Encode(original);
        Assert.Equal(JsonValueKind.Object, document.Root.GetProperty("scenario").ValueKind);
        Assert.Equal(Preview.Value, document.Root.GetProperty("scenario").GetProperty("packageId").GetString());
        Assert.Equal("visual-preview", document.Root.GetProperty("scenario").GetProperty("scenarioId").GetString());

        RemoveScenario(package, "visual-preview.json");
        EditDefinition(package, "preview-courier", ship => ship["fallback"] = "Renamed Courier");
        Dictionary<PackageId, string> available = new()
        {
            [NewlyEnabled] = Path.Combine(_root, "invalid-extra-package"),
            [Preview] = package,
        };

        CheckpointResult<GameSession> admission = GameSessionSaveCodec.RestoreFromPackages(document, Limits, available);

        Assert.True(admission.IsSuccess, admission.Failure?.Path + ": " + admission.Failure?.Message);
        using GameSession restored = admission.Value!;
        Assert.Equal(original.CaptureSnapshot().Stations.Select(item => item.Id),
            restored.CaptureSnapshot().Stations.Select(item => item.Id));
        Assert.Equal(Assert.Single(original.CaptureDialogue()).Id, Assert.Single(restored.CaptureDialogue()).Id);
        Assert.True(restored.DialogueDefinitions.TryGet(
            QualifiedContentKey.Create(Preview.Value, "dialogue", "station-welcome"), out _));
        GameSessionCheckpoint checkpoint = Assert.IsType<GameSessionCheckpoint>(restored.CaptureCheckpoint().Value);
        Assert.Equal([Preview], checkpoint.AuthoredContent!.Catalog.PackageOrder);
        Assert.Equal("Renamed Courier", Assert.Single(checkpoint.RuntimePolicies.ShipDefinitions!)!.Name);
        Assert.True(JsonElement.DeepEquals(document.Root.GetProperty("scenario"), Encode(restored).Root.GetProperty("scenario")));
    }

    [Fact]
    public void RestoreAcceptsContactProfilesAndMetadataAddedAfterSavingAnActiveTopic()
    {
        string package = CopyPreviewPackage();
        var key = QualifiedContentKey.Create(Preview.Value, "dialogue", "station-greeting");
        string dialoguePath = Path.Combine(package, "dialogue.json");
        string manifestPath = Path.Combine(package, "package.json");
        string profiledDialogue = File.ReadAllText(dialoguePath);
        string profiledManifest = File.ReadAllText(manifestPath);
        JsonNode legacyDialogue = JsonNode.Parse(profiledDialogue)!;
        foreach (JsonNode? definition in legacyDialogue["definitions"]!.AsArray())
            definition!["values"]!.AsObject().Remove("playerContact");
        File.WriteAllText(dialoguePath, legacyDialogue.ToJsonString());
        JsonNode legacyManifest = JsonNode.Parse(profiledManifest)!;
        JsonArray documents = legacyManifest["documents"]!.AsArray();
        documents.Remove(documents.Single(document => document!["path"]!.GetValue<string>() == "contact-profiles.json"));
        File.WriteAllText(manifestPath, legacyManifest.ToJsonString());

        using GameSession original = StartPreview(package);
        Assert.Null(original.DialogueDefinitions.Get(key).PlayerContact);
        StationId station = original.CaptureSnapshot().Stations[0].Id;
        var source = new CommandSource(CommandSourceKind.Player, new CommandSourceId("preview-player"));
        Assert.Equal(CommandResultStatus.Accepted, original.SubmitCommand(source, new StartDialogueCommand(
            key, [new("station", new DialogueParticipant.Station(station))])).Result.Status);
        DialogueConversationId conversation = Assert.Single(original.CaptureDialogue()).Id;
        InertSaveDocument saved = Encode(original);

        File.WriteAllText(dialoguePath, profiledDialogue);
        File.WriteAllText(manifestPath, profiledManifest);

        CheckpointResult<GameSession> admission = GameSessionSaveCodec.RestoreFromPackages(saved, Limits,
            new Dictionary<PackageId, string> { [Preview] = package });

        Assert.True(admission.IsSuccess, admission.Failure?.Path + ": " + admission.Failure?.Message);
        using GameSession restored = admission.Value!;
        Assert.Equal(conversation, Assert.Single(restored.CaptureDialogue()).Id);
        Assert.Equal(new DialoguePlayerContact("station"), restored.DialogueDefinitions.Get(key).PlayerContact);
        Assert.True(restored.DialogueDefinitions.TryGetContactProfile(
            QualifiedContentKey.Create(Preview.Value, "station", "aster-relay"), out DialogueContactProfile? profile));
        Assert.Contains(profile.Topics, topic => topic.Key == key);
        Assert.Equal(CommandResultStatus.Accepted, restored.SubmitCommand(source,
            new SelectDialogueChoiceCommand(conversation, "introduce")).Result.Status);
    }

    [Fact]
    public void RestoreRebuildsStationDefinitionsAgainstSavedSystemAndMaterialIdentities()
    {
        using var fixture = new StationContentFixture();
        StaticNewGameLoadResult loaded = fixture.Load();
        Assert.True(loaded.IsSuccess, string.Join(Environment.NewLine, loaded.Diagnostics));
        GameSessionSetup setup = loaded.Setup!;
        using var original = new GameSession(setup,
            new HierarchicalNavigationPlanner(setup.ConnectorTopology, new ChebyshevLocalTravelTimeEstimator(10)));
        InertSaveDocument document = Encode(original);
        RemoveScenario(fixture.PackageDirectory, "minimal.json");
        PackageId core = PackageId.Create("galaxy-command.core");

        CheckpointResult<GameSession> admission = GameSessionSaveCodec.RestoreFromPackages(document, Limits,
            new Dictionary<PackageId, string> { [core] = fixture.PackageDirectory });

        Assert.True(admission.IsSuccess, admission.Failure?.Path + ": " + admission.Failure?.Message);
        using GameSession restored = admission.Value!;
        StationRuntimeSetup restoredSetup = Assert.IsType<StationRuntimeSetup>(
            SaveContentTestFixture.Capture(restored).Stations?.Setup);
        StationDefinition station = Assert.Single(restoredSetup.Definitions.Stations);
        Assert.Equal(new Quantity(3), station.BaseRecipe.Inputs[new(1)]);
        Assert.Equal(new MaterialId(1), restoredSetup.Materials.GetMaterialId(QualifiedContentKey.Parse(StationContentFixture.MaterialA)));
        Assert.True(station.PlacementRules.Allows(GameSessionTestFixture.Position(0, 0)));
        Assert.False(station.PlacementRules.Allows(GameSessionTestFixture.Position(5, 0)));
    }

    [Fact]
    public void SaveFileRemainsCompatibleAfterUnusedDialogueGameplayChanges()
    {
        string package = CopyPreviewPackage();
        using GameSession original = StartPreview(package);
        var store = new SaveFileStore(Path.Combine(_root, "saves"), Limits,
            new SaveMigrationRegistry(SaveFormat.CurrentSchemaVersion, []));
        SaveWriteResult saved = store.Commit("campaign", Encode(original));
        Assert.True(saved.IsSuccess, saved.Failure?.Message);

        var key = QualifiedContentKey.Create(Preview.Value, "dialogue", "station-welcome");
        string path = Path.Combine(package, "dialogue.json");
        JsonNode authored = JsonNode.Parse(File.ReadAllText(path))!;
        JsonNode welcome = authored["definitions"]!.AsArray().Single(definition =>
            definition!["id"]!.GetValue<string>() == key.LocalId.Value)!;
        welcome["values"]!["nodes"]![0]!["choices"]![0]!["transition"]!["outcomeId"] = "welcome-revised";
        File.WriteAllText(path, authored.ToJsonString());

        SaveReadResult loaded = store.Load("campaign", SaveFileSelection.Primary);
        Assert.True(loaded.IsSuccess, loaded.Failure?.Message);
        CheckpointResult<GameSession> admission = GameSessionSaveCodec.RestoreFromPackages(loaded.Document!, Limits,
            new Dictionary<PackageId, string> { [Preview] = package });

        Assert.True(admission.IsSuccess, admission.Failure?.Path + ": " + admission.Failure?.Message);
        using GameSession restored = admission.Value!;
        var source = new CommandSource(CommandSourceKind.Player, new CommandSourceId("preview-player"));
        StationId station = restored.CaptureSnapshot().Stations[0].Id;
        Assert.Equal(CommandResultStatus.Accepted, restored.SubmitCommand(source, new StartDialogueCommand(
            key, [new("station", new DialogueParticipant.Station(station))])).Result.Status);
        DialogueConversationId conversation = Assert.Single(restored.CaptureDialogue()).Id;
        Assert.Equal(CommandResultStatus.Accepted, restored.SubmitCommand(source,
            new SelectDialogueChoiceCommand(conversation, "welcome-ack")).Result.Status);
        DialogueEndedFact ended = Assert.Single(restored.ReadFactsAfter(null, 256).Facts
            .Select(envelope => envelope.Fact).OfType<DialogueEndedFact>());
        Assert.Equal("welcome-revised", ended.OutcomeId);
    }

    [Fact]
    public void RestoreRejectsUnavailableSavedPackage()
    {
        string package = CopyPreviewPackage();
        using GameSession original = StartPreview(package);

        CheckpointResult<GameSession> admission = GameSessionSaveCodec.RestoreFromPackages(Encode(original), Limits,
            new Dictionary<PackageId, string> { [NewlyEnabled] = package });

        Assert.Null(admission.Value);
        Assert.Equal(CheckpointFailureKind.IncompatibleContent, admission.Failure!.Kind);
    }

    [Fact]
    public void RestoreReturnsSchemaFailureForNullAuthoredReference()
    {
        string package = CopyPreviewPackage();
        using GameSession original = StartPreview(package);
        InertSaveDocument saved = Encode(original);
        JsonNode root = JsonNode.Parse(saved.Root.GetRawText())!;
        root["checkpoint"]!["runtimePolicies"]!["sensorDeployableDefinitions"]![0] = null;
        using JsonDocument malformed = JsonDocument.Parse(root.ToJsonString());

        CheckpointResult<GameSession> admission = GameSessionSaveCodec.RestoreFromPackages(
            new InertSaveDocument(saved.SchemaVersion, malformed.RootElement), Limits,
            new Dictionary<PackageId, string> { [Preview] = package });

        Assert.Null(admission.Value);
        Assert.Equal(CheckpointFailureKind.InvalidSchema, admission.Failure!.Kind);
        Assert.StartsWith("$.checkpoint.runtimePolicies.sensorDeployableDefinitions", admission.Failure.Path,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoreRejectsMissingOrChangedDefinitionsDeterministically(bool remove)
    {
        string package = CopyPreviewPackage();
        using GameSession original = StartPreview(package);
        InertSaveDocument document = Encode(original);
        RemoveScenario(package, "visual-preview.json");
        if (remove)
        {
            EditDefinitions(package, definitions => definitions.Remove(
                definitions.Single(item => item!["id"]!.GetValue<string>() == "preview-courier")));
        }
        else
        {
            EditDefinition(package, "preview-courier", ship => ship["values"]!["baseMassKilograms"] = 20_000);
        }

        CheckpointResult<GameSession> serial = GameSessionSaveCodec.RestoreFromPackages(document, Limits,
            new Dictionary<PackageId, string> { [Preview] = package, [NewlyEnabled] = _root });
        CheckpointResult<GameSession> parallel = GameSessionSaveCodec.RestoreFromPackages(document, Limits,
            new Dictionary<PackageId, string> { [NewlyEnabled] = _root, [Preview] = package }, maximumDegreeOfParallelism: 4);

        Assert.Null(serial.Value);
        Assert.Null(parallel.Value);
        Assert.Equal(CheckpointFailureKind.IncompatibleContent, serial.Failure!.Kind);
        Assert.Equal(serial.Failure, parallel.Failure);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string CopyPreviewPackage() => SaveContentTestFixture.CopyPreviewPackage(Path.Combine(_root, Preview.Value));

    private static GameSession StartPreview(string package)
    {
        StaticNewGameLoadResult loaded = StaticNewGameLoader.Load([package], Preview,
            LocalContentId.Create("visual-preview"), GameSessionTestFixture.RootSeed, 2048, 1);
        Assert.True(loaded.IsSuccess, string.Join(Environment.NewLine, loaded.Diagnostics));
        GameSessionSetup setup = loaded.Setup!;
        return new GameSession(setup, new HierarchicalNavigationPlanner(setup.ConnectorTopology,
            new ChebyshevLocalTravelTimeEstimator(10)));
    }

    private static InertSaveDocument Encode(GameSession session)
    {
        CheckpointResult<InertSaveDocument> result = GameSessionSaveCodec.Encode(
            SaveContentTestFixture.Capture(session), new(Guid.Empty, DateTimeOffset.UnixEpoch, "save-package-admission-test"), Limits);
        Assert.True(result.IsSuccess, result.Failure?.Path + ": " + result.Failure?.Message);
        return result.Value!;
    }

    private static void RemoveScenario(string package, string scenarioFile)
    {
        string manifestPath = Path.Combine(package, "package.json");
        JsonObject manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        JsonArray documents = manifest["documents"]!.AsArray();
        documents.Remove(documents.Single(document => document!["kind"]!.GetValue<string>() == "scenario"));
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        File.Delete(Path.Combine(package, scenarioFile));
    }

    private static void EditDefinition(string package, string id, Action<JsonNode> edit) =>
        EditDefinitions(package, definitions => edit(definitions.Single(item => item!["id"]!.GetValue<string>() == id)!));

    private static void EditDefinitions(string package, Action<JsonArray> edit)
    {
        string definitionsPath = Path.Combine(package, "definitions.json");
        JsonObject document = JsonNode.Parse(File.ReadAllText(definitionsPath))!.AsObject();
        edit(document["definitions"]!.AsArray());
        File.WriteAllText(definitionsPath, document.ToJsonString());
    }
}
