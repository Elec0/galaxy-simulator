using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

public sealed class LocalSaveGameLoaderTests : IDisposable
{
    private static readonly PackageId Preview = PackageId.Create("galaxy-command.preview");
    private static readonly SaveJsonLimits Limits = new(16_777_216, 128, 65_536, 100_000);
    private readonly string _root = Directory.CreateTempSubdirectory("galaxy-local-save-").FullName;

    [Fact]
    public void DiscoveryReturnsExistingNamesAndChangesRevisionForAnEditedName()
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Mission / α");
        CommitPreview(package, "slot-1", "Current mission");
        File.WriteAllText(Path.Combine(_root, "slot-2.backup.json"), "{}");
        File.WriteAllText(Path.Combine(_root, ".slot-2.tmp"), "{}");
        LocalSaveGameLoader loader = Loader(package);

        LocalSaveSlot first = Assert.Single(loader.Discover().Slots);
        Assert.Equal("slot-1", first.SlotId);
        Assert.Equal("Current mission", first.DisplayName);
        Assert.NotEmpty(first.RevisionToken!);

        string path = Path.Combine(_root, "slot-1.json");
        JsonObject edited = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edited["displayName"] = "Edited mission";
        File.WriteAllText(path, edited.ToJsonString());

        LocalSaveSlot second = Assert.Single(loader.Discover().Slots);
        Assert.Equal("Edited mission", second.DisplayName);
        Assert.NotEqual(first.RevisionToken, second.RevisionToken);
    }

    [Fact]
    public void LoadRestoresCapturedTimeThroughCompatibleContent()
    {
        string package = CopyPreviewPackage();
        IReadOnlyList<StaticGalaxyLayoutEntry> layout = CommitPreview(package, "slot-1", "Saved mission");

        LocalSaveLoadResult result = Loader(package).Load("slot-1");

        Assert.Null(result.Failure);
        LocalSavedGame game = Assert.IsType<LocalSavedGame>(result.Game);
        using GameSession session = game.Session;
        Assert.Equal(new SimulationTime(200), session.CurrentTime);
        Assert.Equal(new CommandSourceId("preview-player"), game.PlayerCommandSource.Id);
        Assert.Equal([Preview], game.Content.PackageOrder);
        Assert.Equal(layout.ToArray(), game.GalaxyLayout!.ToArray());
        Assert.Contains(QualifiedContentKey.Create(Preview.Value, "sensor-deployable", "satellite"),
            session.CaptureCargoPriorityTypes());
    }

    [Theory]
    [InlineData("unregistered", SaveContentFailureKind.Missing, "package-not-registered", null, null)]
    [InlineData("missing-directory", SaveContentFailureKind.Missing, "package-manifest-missing", "package.json", null)]
    [InlineData("different-definition", SaveContentFailureKind.Incompatible, "definition-fingerprint-mismatch", "definitions.json", "0.2.0")]
    [InlineData("different-dependencies", SaveContentFailureKind.Incompatible, "package-dependencies-mismatch", "package.json", "0.1.0")]
    [InlineData("invalid-document", SaveContentFailureKind.Invalid, "GC-CONTENT-0003", "definitions.json", "0.1.0")]
    [InlineData("invalid-manifest", SaveContentFailureKind.Invalid, "GC-CONTENT-0003", "package.json", null)]
    [InlineData("invalid-document-path", SaveContentFailureKind.Invalid, "GC-CONTENT-0007", "package.json", "0.1.0")]
    [InlineData("untrusted-field", SaveContentFailureKind.Invalid, "GC-CONTENT-0005", "definitions.json", "0.1.0")]
    [InlineData("duplicate-untrusted-field", SaveContentFailureKind.Invalid, "GC-CONTENT-0004", "definitions.json", "0.1.0")]
    public void LoadExplainsContentFailureWithoutChangingTheSave(string condition, SaveContentFailureKind kind,
        string code, string? expectedDocument, string? expectedInstalledVersion)
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Recorded mission");
        string savePath = Path.Combine(_root, "slot-1.json");
        byte[] before = File.ReadAllBytes(savePath);
        var registered = new Dictionary<PackageId, string> { [Preview] = package };
        string definitionsPath = Path.Combine(package, "definitions.json");
        string manifestPath = Path.Combine(package, "package.json");
        switch (condition)
        {
            case "unregistered":
                registered.Clear();
                break;
            case "missing-directory":
                Directory.Delete(package, recursive: true);
                break;
            case "different-definition":
                JsonObject definitions = JsonNode.Parse(File.ReadAllText(definitionsPath))!.AsObject();
                JsonNode courier = definitions["definitions"]!.AsArray()
                    .Single(definition => definition!["id"]!.GetValue<string>() == "preview-courier")!;
                courier["values"]!["baseMassKilograms"] = 20_000;
                File.WriteAllText(definitionsPath, definitions.ToJsonString());
                JsonObject manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
                manifest["packageVersion"] = "0.2.0";
                File.WriteAllText(manifestPath, manifest.ToJsonString());
                break;
            case "different-dependencies":
                JsonObject changed = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
                changed["dependencies"]!.AsArray().Add("new-dependency");
                File.WriteAllText(manifestPath, changed.ToJsonString());
                break;
            case "invalid-document":
                File.WriteAllText(definitionsPath, "{broken");
                break;
            case "invalid-manifest":
                File.WriteAllText(manifestPath, "{broken");
                break;
            case "invalid-document-path":
                JsonObject invalidPath = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
                invalidPath["documents"]![0]!["path"] = "invalid\0document.json";
                File.WriteAllText(manifestPath, invalidPath.ToJsonString());
                break;
            case "untrusted-field":
                JsonObject invalidDocument = JsonNode.Parse(File.ReadAllText(definitionsPath))!.AsObject();
                invalidDocument["PrivateAuthoredName"] = true;
                File.WriteAllText(definitionsPath, invalidDocument.ToJsonString());
                break;
            case "duplicate-untrusted-field":
                string original = File.ReadAllText(definitionsPath);
                File.WriteAllText(definitionsPath, "{\"PrivateAuthoredName\":true,\"PrivateAuthoredName\":true," + original[1..]);
                break;
        }

        LocalSaveLoadResult result = new LocalSaveGameLoader(_root, registered).Load("slot-1");

        Assert.Null(result.Game);
        Assert.Equal(LocalSaveFailureKind.IncompatibleContent, result.Failure!.Kind);
        Assert.Equal(code, result.Failure.Code);
        SaveContentFailure detail = Assert.IsType<SaveContentFailure>(result.Failure.Content);
        Assert.Equal(kind, detail.Kind);
        Assert.Equal(Preview, detail.PackageId);
        Assert.Equal("0.1.0", detail.RequiredVersion?.Value);
        Assert.Equal(expectedInstalledVersion, detail.AvailableVersion?.Value);
        Assert.Equal(expectedDocument, detail.Document);
        Assert.Equal(condition == "different-definition" ? "preview-courier" : null, detail.DefinitionKey?.LocalId.Value);
        if (condition is "untrusted-field" or "duplicate-untrusted-field") Assert.Null(detail.FieldPath);
        Assert.Equal(before, File.ReadAllBytes(savePath));
    }

    [Fact]
    public void MissingScenarioFieldRejectsEarlierDevelopmentFormatWithoutChangingSource()
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Saved mission");
        string path = Path.Combine(_root, "slot-1.json");
        JsonObject legacy = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        legacy.Remove("scenario");
        File.WriteAllText(path, legacy.ToJsonString());
        byte[] original = File.ReadAllBytes(path);

        LocalSaveGameLoader loader = Loader(package);
        Assert.Equal("$.scenario", Assert.Single(loader.Discover().Slots).Failure?.Path);
        LocalSaveLoadResult result = loader.Load("slot-1");

        Assert.Null(result.Game);
        Assert.Equal(LocalSaveFailureKind.Unreadable, result.Failure?.Kind);
        Assert.Equal("$.scenario", result.Failure?.Path);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void ExplicitlyAbsentScenarioLoadsWithoutLayout()
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Saved mission");
        string path = Path.Combine(_root, "slot-1.json");
        JsonObject document = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        document["scenario"] = null;
        File.WriteAllText(path, document.ToJsonString());

        LocalSaveLoadResult result = Loader(package).Load("slot-1");

        LocalSavedGame game = Assert.IsType<LocalSavedGame>(result.Game);
        using GameSession session = game.Session;
        Assert.Equal(new SimulationTime(200), session.CurrentTime);
        Assert.Null(game.GalaxyLayout);
    }

    [Fact]
    public void UnavailableRecordedScenarioPreventsDesktopPublication()
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Saved mission");
        File.Delete(Path.Combine(package, "visual-preview.json"));

        LocalSaveLoadResult result = Loader(package).Load("slot-1");

        Assert.Null(result.Game);
        Assert.Equal(LocalSaveFailureKind.IncompatibleContent, result.Failure!.Kind);
        Assert.Equal("$.scenario", result.Failure.Path);
        SaveContentFailure detail = Assert.IsType<SaveContentFailure>(result.Failure.Content);
        Assert.Equal(SaveContentFailureKind.Unknown, detail.Kind);
        Assert.Equal(Preview, detail.PackageId);
        Assert.Equal("0.1.0", detail.RequiredVersion?.Value);
        Assert.Equal("0.1.0", detail.AvailableVersion?.Value);
    }

    [Theory]
    [InlineData("systems", SaveContentFailureKind.Incompatible)]
    [InlineData("galaxyLayout", SaveContentFailureKind.Invalid)]
    public void ChangedRecordedScenarioNamesTheValidatedPackage(string changedField, SaveContentFailureKind expectedKind)
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Saved mission");
        string scenarioPath = Path.Combine(package, "visual-preview.json");
        JsonObject scenario = JsonNode.Parse(File.ReadAllText(scenarioPath))!.AsObject();
        if (changedField == "systems")
            scenario["values"]!["systems"]![0]!["id"] = "different-system";
        else
            scenario["values"]!["galaxyLayout"]![0]!["x"] = "invalid-coordinate";
        File.WriteAllText(scenarioPath, scenario.ToJsonString());

        LocalSaveLoadResult result = Loader(package).Load("slot-1");

        Assert.Null(result.Game);
        SaveContentFailure detail = Assert.IsType<SaveContentFailure>(result.Failure?.Content);
        Assert.Equal(expectedKind, detail.Kind);
        Assert.Equal(Preview, detail.PackageId);
        Assert.Equal("0.1.0", detail.RequiredVersion?.Value);
        Assert.Equal("0.1.0", detail.AvailableVersion?.Value);
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("""{"fallback":"\uD800"}""")]
    public void UnreadableUnrelatedScenarioDoesNotPreventRecoveringRecordedLayout(string unreadableScenario)
    {
        string package = CopyPreviewPackage();
        IReadOnlyList<StaticGalaxyLayoutEntry> layout = CommitPreview(package, "slot-1", "Saved mission");
        string manifestPath = Path.Combine(package, "package.json");
        JsonObject manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["documents"]!.AsArray().Add(new JsonObject { ["path"] = "unrelated.json", ["kind"] = "scenario" });
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        File.WriteAllText(Path.Combine(package, "unrelated.json"), unreadableScenario);

        LocalSaveLoadResult result = Loader(package).Load("slot-1");

        Assert.Null(result.Failure);
        LocalSavedGame game = Assert.IsType<LocalSavedGame>(result.Game);
        using GameSession session = game.Session;
        Assert.Equal(layout.ToArray(), game.GalaxyLayout!.ToArray());
    }

    [Fact]
    public void InvalidPrimaryRequiresExplicitBackupSelection()
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Saved mission");
        CommitPreview(package, "slot-1", "Later mission");
        File.WriteAllText(Path.Combine(_root, "slot-1.json"), "{broken");
        LocalSaveGameLoader loader = Loader(package);

        LocalSaveLoadResult primary = loader.Load("slot-1");

        Assert.Null(primary.Game);
        Assert.Equal(LocalSaveFailureKind.Unreadable, primary.Failure!.Kind);
        Assert.True(primary.BackupAvailable);
        Assert.Equal("slot-1", Assert.Single(loader.Discover().Slots).SlotId);

        LocalSaveLoadResult backup = loader.Load("slot-1", useBackup: true);
        Assert.Null(backup.Failure);
        using GameSession session = Assert.IsType<LocalSavedGame>(backup.Game).Session;
        Assert.Equal(new SimulationTime(200), session.CurrentTime);
    }

    [Theory]
    [InlineData("Voyage / α", "Voyage / α")]
    [InlineData(null, "1970-01-01T00:00:00.0000000Z")]
    public void ManualSaveCreatesNamedSlotThatRestoresTheCapturedTime(string? name, string expectedName)
    {
        string package = CopyPreviewPackage();
        using GameSession original = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);

        LocalManualSaveResult written = loader.SaveNew(original, name, DateTimeOffset.UnixEpoch, "local-save-test");

        Assert.Null(written.Failure);
        LocalSaveSlot discovered = Assert.Single(loader.Discover().Slots);
        Assert.Equal(written.Slot, discovered);
        Assert.Equal(expectedName, discovered.DisplayName);
        using GameSession restored = Assert.IsType<LocalSavedGame>(loader.Load(discovered.SlotId).Game).Session;
        Assert.Equal(original.CurrentTime, restored.CurrentTime);
    }

    [Fact]
    public void AutosaveRotatesOnlyReservedSlotsAndRetainsThePublishedBackup()
    {
        string package = CopyPreviewPackage();
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        LocalSaveSlot manual = Assert.IsType<LocalSaveSlot>(loader.SaveNew(session, "Manual", start, "local-save-test").Slot);
        string manualPath = Path.Combine(_root, manual.SlotId + ".json");
        byte[] manualBytes = File.ReadAllBytes(manualPath);
        LocalSaveSlot first = Assert.IsType<LocalSaveSlot>(loader.SaveAutosave(session, 2, start.AddMinutes(1), "local-save-test").Slot);
        Assert.NotNull(loader.SaveAutosave(session, 2, start.AddMinutes(2), "local-save-test").Slot);
        string firstPath = Path.Combine(_root, first.SlotId + ".json");
        byte[] firstBytes = File.ReadAllBytes(firstPath);

        LocalSaveSlot rotated = Assert.IsType<LocalSaveSlot>(loader.SaveAutosave(session, 2, start.AddMinutes(3), "local-save-test").Slot);

        Assert.Equal("autosave-01", first.SlotId);
        Assert.Equal(first.SlotId, rotated.SlotId);
        Assert.True(rotated.IsAutosave);
        Assert.Equal(rotated.CapturedAtUtc, rotated.DisplayName);
        Assert.Equal(2, loader.Discover().Slots.Count(slot => slot.IsAutosave));
        Assert.Equal(manual, Assert.Single(loader.Discover(includeAutosaves: false).Slots));
        Assert.Equal(manualBytes, File.ReadAllBytes(manualPath));
        Assert.Equal(firstBytes, File.ReadAllBytes(Path.Combine(_root, first.SlotId + ".backup.json")));
        Assert.NotNull(loader.Overwrite(session, rotated, "Manual overwrite", start.AddMinutes(4), "local-save-test").Failure);
        using GameSession restored = Assert.IsType<LocalSavedGame>(loader.Load(rotated.SlotId).Game).Session;
        Assert.Equal(session.CurrentTime, restored.CurrentTime);
    }

    [Fact]
    public void AutosaveShrinksRetentionAfterSuccessfulWrite()
    {
        string package = CopyPreviewPackage();
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        for (int minute = 1; minute <= 3; minute++)
        {
            Assert.NotNull(loader.SaveAutosave(session, 3, start.AddMinutes(minute), "local-save-test").Slot);
        }

        LocalAutosaveResult result = loader.SaveAutosave(session, 1, start.AddMinutes(4), "local-save-test");

        Assert.NotNull(result.Slot);
        Assert.Null(result.CleanupFailure);
        Assert.Equal(result.Slot, Assert.Single(loader.Discover().Slots));
    }

    [Fact]
    public void FailedAutosaveKeepsExistingPrimaryAndDoesNotReduceRetention()
    {
        string package = CopyPreviewPackage();
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        LocalSaveSlot first = Assert.IsType<LocalSaveSlot>(loader.SaveAutosave(session, 2, start.AddMinutes(1), "local-save-test").Slot);
        LocalSaveSlot second = Assert.IsType<LocalSaveSlot>(loader.SaveAutosave(session, 2, start.AddMinutes(2), "local-save-test").Slot);
        string firstPath = Path.Combine(_root, first.SlotId + ".json");
        string secondPath = Path.Combine(_root, second.SlotId + ".json");
        byte[] firstBytes = File.ReadAllBytes(firstPath);
        byte[] secondBytes = File.ReadAllBytes(secondPath);
        Directory.CreateDirectory(Path.Combine(_root, first.SlotId + ".backup.json"));

        LocalAutosaveResult result = loader.SaveAutosave(session, 1, start.AddMinutes(3), "local-save-test");

        Assert.NotNull(result.Failure);
        Assert.Null(result.Slot);
        Assert.Equal(firstBytes, File.ReadAllBytes(firstPath));
        Assert.Equal(secondBytes, File.ReadAllBytes(secondPath));
    }

    [Fact]
    public void ContinueAfterRestartKeepsTheLatestSlotWhenItsPrimaryBecomesCorrupt()
    {
        string package = CopyPreviewPackage();
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        Assert.NotNull(loader.SaveNew(session, "Older manual", start, "local-save-test").Slot);
        Assert.NotNull(loader.SaveAutosave(session, 1, start.AddMinutes(1), "local-save-test").Slot);
        LocalSaveSlot latest = Assert.IsType<LocalSaveSlot>(loader.SaveAutosave(session, 1, start.AddMinutes(2), "local-save-test").Slot);
        File.WriteAllText(Path.Combine(_root, latest.SlotId + ".json"), "{broken");

        LocalSaveGameLoader restarted = Loader(package);
        LocalSaveSlot continuation = Assert.IsType<LocalSaveSlot>(restarted.FindLastCommittedSave());
        Assert.Equal(latest.SlotId, continuation.SlotId);
        Assert.Equal(latest.DisplayName, continuation.DisplayName);
        Assert.Equal(latest.CapturedAtUtc, continuation.CapturedAtUtc);
        Assert.Equal(LocalSaveFailureKind.Unreadable, continuation.Failure?.Kind);
        LocalSaveLoadResult primary = restarted.Load(continuation.SlotId);
        Assert.Null(primary.Game);
        Assert.True(primary.BackupAvailable);
        using GameSession restored = Assert.IsType<LocalSavedGame>(restarted.Load(continuation.SlotId, useBackup: true).Game).Session;
        Assert.Equal(session.CurrentTime, restored.CurrentTime);
    }

    [Fact]
    public void ContinueFallsBackToNewestReadablePrimaryWhenThePointerCannotBeRead()
    {
        string package = CopyPreviewPackage();
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        Assert.NotNull(loader.SaveAutosave(session, 1, start, "local-save-test").Slot);
        LocalSaveSlot latest = Assert.IsType<LocalSaveSlot>(loader.SaveNew(session, "Last manual", start.AddMinutes(1), "local-save-test").Slot);
        File.WriteAllText(Path.Combine(_root, ".last-committed.json"), "{broken");

        Assert.Equal(latest, Loader(package).FindLastCommittedSave());
    }

    [Fact]
    public void ContinueKeepsItsKnownSlotWhenOptionalPointerMetadataIsUnavailable()
    {
        string package = CopyPreviewPackage();
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        LocalSaveSlot latest = Assert.IsType<LocalSaveSlot>(loader.SaveNew(session, "Latest", DateTimeOffset.UnixEpoch, "local-save-test").Slot);
        File.WriteAllText(Path.Combine(_root, ".last-committed.json"), new JsonObject { ["SlotId"] = latest.SlotId }.ToJsonString());
        File.WriteAllText(Path.Combine(_root, latest.SlotId + ".json"), "{broken");

        LocalSaveSlot continuation = Assert.IsType<LocalSaveSlot>(Loader(package).FindLastCommittedSave());

        Assert.Equal(latest.SlotId, continuation.SlotId);
        Assert.Null(continuation.DisplayName);
        Assert.Null(continuation.CapturedAtUtc);
        Assert.Equal(LocalSaveFailureKind.Unreadable, continuation.Failure?.Kind);
    }

    [Fact]
    public void PointerFailureDoesNotRollBackTheCommittedSave()
    {
        string package = CopyPreviewPackage();
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        Directory.CreateDirectory(Path.Combine(_root, ".last-committed.json"));

        LocalManualSaveResult result = loader.SaveNew(session, "Keep save", DateTimeOffset.UnixEpoch, "local-save-test");

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.MetadataFailure);
        Assert.Equal(result.Slot, Loader(package).FindLastCommittedSave());
    }

    [Fact]
    public void ManualOverwriteRequiresTheRevisionThatWasConfirmed()
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Saved mission");
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        LocalSaveSlot selection = Assert.Single(loader.Discover().Slots);
        string path = Path.Combine(_root, "slot-1.json");
        JsonObject edited = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        edited["displayName"] = "Externally renamed mission";
        File.WriteAllText(path, edited.ToJsonString());
        byte[] external = File.ReadAllBytes(path);

        LocalManualSaveResult stale = loader.Overwrite(session, selection, "Saved again", DateTimeOffset.UnixEpoch, "local-save-test");

        Assert.Equal(LocalSaveFailureKind.StaleRevision, stale.Failure?.Kind);
        Assert.Equal(external, File.ReadAllBytes(path));
        LocalSaveSlot reviewed = Assert.IsType<LocalSaveSlot>(stale.CurrentSlot);
        Assert.Equal("Externally renamed mission", reviewed.DisplayName);
        Assert.NotEqual(selection.RevisionToken, reviewed.RevisionToken);

        LocalManualSaveResult accepted = loader.Overwrite(session, reviewed, "Saved again", DateTimeOffset.UnixEpoch, "local-save-test");

        Assert.Null(accepted.Failure);
        Assert.Equal(selection.SlotId, accepted.Slot?.SlotId);
        Assert.Equal("Saved again", accepted.Slot?.DisplayName);
        Assert.Equal(external, File.ReadAllBytes(Path.Combine(_root, "slot-1.backup.json")));
    }

    [Fact]
    public void ManualOverwriteOfARemovedSlotDoesNotRecreateIt()
    {
        string package = CopyPreviewPackage();
        CommitPreview(package, "slot-1", "Saved mission");
        using GameSession session = CreatePreviewSession(package, out _);
        LocalSaveGameLoader loader = Loader(package);
        LocalSaveSlot selection = Assert.Single(loader.Discover().Slots);
        string path = Path.Combine(_root, "slot-1.json");
        File.Delete(path);

        LocalManualSaveResult result = loader.Overwrite(session, selection, null, DateTimeOffset.UnixEpoch, "local-save-test");

        Assert.Equal(LocalSaveFailureKind.StaleRevision, result.Failure?.Kind);
        Assert.Null(result.CurrentSlot);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ManualSaveRejectsADisposedSessionWithoutCreatingAFile()
    {
        string package = CopyPreviewPackage();
        GameSession session = CreatePreviewSession(package, out _);
        session.Dispose();
        LocalSaveGameLoader loader = Loader(package);

        LocalManualSaveResult result = loader.SaveNew(session, null, DateTimeOffset.UnixEpoch, "local-save-test");

        Assert.False(result.IsSuccess);
        Assert.NotNull(result.Failure);
        Assert.Empty(loader.Discover().Slots);
    }

    [Fact]
    public void UnreadablePrimaryWithMalformedPropertyNameDoesNotBreakTheSaveList()
    {
        string package = CopyPreviewPackage();
        const string malformed = """{"\uD800":null}""";
        File.WriteAllText(Path.Combine(_root, "slot-1.json"), malformed);

        LocalSaveSlot slot = Assert.Single(Loader(package).Discover().Slots);

        Assert.Equal("slot-1", slot.SlotId);
        Assert.Equal(LocalSaveFailureKind.Unreadable, slot.Failure?.Kind);
        Assert.NotEmpty(slot.RevisionToken!);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string CopyPreviewPackage() => SaveContentTestFixture.CopyPreviewPackage(Path.Combine(_root, Preview.Value));

    private LocalSaveGameLoader Loader(string package) => new(_root,
        new Dictionary<PackageId, string> { [Preview] = package });

    private ReadOnlyCollection<StaticGalaxyLayoutEntry> CommitPreview(string package, string slot, string name)
    {
        using GameSession session = CreatePreviewSession(package, out StaticNewGameLoadResult loaded);
        CheckpointResult<InertSaveDocument> encoded = GameSessionSaveCodec.Encode(SaveContentTestFixture.Capture(session),
            new(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "local-save-test", name), Limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Message);
        var files = new SaveFileStore(_root, Limits, new SaveMigrationRegistry(SaveFormat.CurrentSchemaVersion, []));
        Assert.True(files.Commit(slot, encoded.Value!).IsSuccess);
        return loaded.GalaxyLayout!;
    }

    private static GameSession CreatePreviewSession(string package, out StaticNewGameLoadResult loaded)
    {
        loaded = StaticNewGameLoader.Load([package], Preview, LocalContentId.Create("visual-preview"),
            GameSessionTestFixture.RootSeed, 64, 1);
        Assert.True(loaded.IsSuccess, string.Join(Environment.NewLine, loaded.Diagnostics));
        GameSessionSetup setup = loaded.Setup!;
        var session = new GameSession(setup, new HierarchicalNavigationPlanner(setup.ConnectorTopology,
            new ChebyshevLocalTravelTimeEstimator(10)));
        session.AdvanceTo(new SimulationTime(200));
        return session;
    }
}
