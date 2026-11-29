using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

/// <summary>Provides an actual resolved catalog for sessions composed from typed test inputs.</summary>
internal static class SaveContentTestFixture
{
    private static readonly ConditionalWeakTable<GameSession, SaveContentContext> ContentBySession = new();

    /// <summary>Copies the authored preview before tests mutate or relocate package files.</summary>
    internal static string CopyPreviewPackage(string target)
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "GalaxyCommand.slnx")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        string source = Path.Combine(repository.FullName, "content", "development", "galaxy-command.preview");
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        return target;
    }

    internal static CheckpointResult<InertSaveDocument> Encode(GameSession session,
        GameSessionSaveMetadata metadata, SaveJsonLimits limits, PhysicalDefinitionCatalog? physical = null)
    {
        GameSessionCheckpoint checkpoint = Capture(session);
        return checkpoint.AuthoredContent is null
            ? GameSessionSaveCodec.Encode(checkpoint, metadata, limits, Context(session, checkpoint, physical))
            : GameSessionSaveCodec.Encode(checkpoint, metadata, limits);
    }

    /// <summary>Reuses the original catalog and bindings so restore never derives authority from the saved bytes.</summary>
    internal static CheckpointResult<GameSession> Restore(InertSaveDocument document, SaveJsonLimits limits,
        GameSession original, PhysicalDefinitionCatalog? definitions = null,
        MaterialInventoryCompatibilityMap? materialCompatibility = null,
        InteractionBatchExecution? interactionExecution = null, DialogueDefinitionCatalog? dialogueDefinitions = null)
    {
        SaveContentContext content = Context(original, Capture(original), definitions);
        CheckpointResult<GameSession> result = GameSessionSaveCodec.Restore(document, limits, content,
            definitions: definitions, materialCompatibility: materialCompatibility,
            interactionExecution: interactionExecution, dialogueDefinitions: dialogueDefinitions);
        if (result.Value is { } restored)
        {
            ContentBySession.Add(restored, content);
        }

        return result;
    }

    internal static GameSessionCheckpoint Capture(GameSession session)
    {
        CheckpointResult<GameSessionCheckpoint> result = session.CaptureCheckpoint();
        Assert.True(result.IsSuccess, result.Failure?.Path + ": " + result.Failure?.Message);
        return result.Value!;
    }

    private static SaveContentContext Context(GameSession session, GameSessionCheckpoint checkpoint,
        PhysicalDefinitionCatalog? physical) =>
        ContentBySession.GetValue(session, _ => checkpoint.AuthoredContent is { } authored
            ? new SaveContentContext(authored, checkpoint)
            : ResolveSyntheticContent(checkpoint, physical));

    /// <summary>Records fixture definition inputs in packages and resolves them through the production catalog pipeline.</summary>
    private static SaveContentContext ResolveSyntheticContent(GameSessionCheckpoint checkpoint,
        PhysicalDefinitionCatalog? physical)
    {
        var codec = new CheckpointValueCodec();
        CheckpointJsonContracts.Register(codec);
        var definitions = new Dictionary<QualifiedContentKey, ContentDefinitionSource>();
        var ships = new Dictionary<ConstructionDesignId, QualifiedContentKey>();
        var principals = new Dictionary<PrincipalId, QualifiedContentKey>();

        foreach (ShipDesignPolicyCheckpoint? ship in checkpoint.RuntimePolicies.ShipDefinitions ?? [])
        {
            Assert.NotNull(ship);
            var key = FixtureKey("ship-design", ship.Id.Value);
            ships.Add(ship.Id, key);
            Add(key, ship);
        }

        foreach (RelationshipPrincipalCheckpoint? principal in checkpoint.Relationships.Principals)
        {
            Assert.NotNull(principal);
            var key = FixtureKey("principal", principal.Id.Value);
            principals.Add(principal.Id, key);
            Add(key, principal);
        }

        var standingPolicy = QualifiedContentKey.Create("save.fixture", "standing-policy", "default");
        Add(standingPolicy, checkpoint.Relationships.StandingPolicy!);

        foreach (SensorDeployableDefinitionCheckpoint? sensor in checkpoint.RuntimePolicies.SensorDeployableDefinitions ?? [])
        {
            Assert.NotNull(sensor?.Key);
            Add(sensor.Key, sensor);
        }

        if (checkpoint.RuntimePolicies.CargoPolicy is { Key: { } cargoKey } cargo)
        {
            Add(cargoKey, cargo);
        }

        if (checkpoint.Stations is { Setup: var stationSetup })
        {
            foreach (StationDefinition station in stationSetup.Definitions.Stations)
            {
                Add(station.Key, station);
            }

            foreach (StationModuleDefinition module in stationSetup.Definitions.Modules)
            {
                Add(module.Key, module);
            }

            foreach (PhysicalDefinition material in stationSetup.Materials.Mappings.Values)
            {
                Add(material.Key, material);
            }

            if (stationSetup.StorageLossPolicy is { } lossPolicy)
            {
                Add(lossPolicy.Key, lossPolicy);
            }
        }

        foreach (PhysicalDefinition definition in physical?.Definitions ?? [])
        {
            if (!definitions.ContainsKey(definition.Key))
            {
                Add(definition.Key, definition);
            }
        }

        foreach (DialogueDefinitionCompatibility dialogue in checkpoint.Dialogue?.Definitions ?? [])
        {
            Add(dialogue.Key, dialogue);
        }

        ResolvedContentSet catalog = ResolvePackages(definitions.Values);
        return new SaveContentContext(catalog, ships, principals, standingPolicy, checkpoint);

        // These typed inputs model already-resolved fixture definitions. Their neutral values
        // still participate in the same fingerprint calculation and envelope as authored ones.
        void Add<T>(QualifiedContentKey key, T definition)
        {
            definitions.Add(key, new ContentDefinitionSource(key, key.LocalId.Value, [],
                (ContentObjectValue)ToContentValue(codec.Encode(definition))));
        }
    }

    private static QualifiedContentKey FixtureKey(string kind, ulong id) =>
        QualifiedContentKey.Create("save.fixture", kind, id.ToString(CultureInfo.InvariantCulture));

    /// <summary>Writes immutable packages and cleans up their files after resolving the in-memory catalog.</summary>
    private static ResolvedContentSet ResolvePackages(IReadOnlyCollection<ContentDefinitionSource> definitions)
    {
        var limits = ContentJsonLimits.ProductionDefaults;
        string root = Directory.CreateTempSubdirectory("galaxy-save-fixture-").FullName;
        try
        {
            var directories = new List<string>();
            foreach (var group in definitions.GroupBy(definition => definition.Key.PackageId))
            {
                string directory = Directory.CreateDirectory(Path.Combine(root, group.Key.Value)).FullName;
                directories.Add(directory);
                var manifest = new ContentPackageSource(group.Key, [],
                    [new("definitions.json", ContentDocumentKind.Definitions)], PackageVersion.Create("1.0.0"));
                File.WriteAllBytes(Path.Combine(directory, "package.json"), ContentJsonAdapter.WritePackage(manifest, limits));
                File.WriteAllBytes(Path.Combine(directory, "definitions.json"),
                    ContentJsonAdapter.WriteDefinitions(new ContentDefinitionsSource(group), limits));
            }

            var kinds = new ContentKindRegistry(definitions.Select(definition => definition.Key.ContentKind).Distinct());
            ContentValidationResult result = ContentPipeline.Validate(directories, new(limits, kinds, 1));
            Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics));
            return result.Content!;
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Preserves definition values in the format-neutral fixture catalog.</summary>
    private static ContentValue ToContentValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => new ContentObjectValue(value.EnumerateObject()
            .Select(property => KeyValuePair.Create(property.Name, ToContentValue(property.Value)))),
        JsonValueKind.Array => new ContentArrayValue(value.EnumerateArray().Select(ToContentValue)),
        JsonValueKind.String => new ContentStringValue(value.GetString()!),
        JsonValueKind.Number => new ContentNumberValue(value.GetDecimal()),
        JsonValueKind.True => new ContentBooleanValue(true),
        JsonValueKind.False => new ContentBooleanValue(false),
        JsonValueKind.Null => ContentNullValue.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };
}
