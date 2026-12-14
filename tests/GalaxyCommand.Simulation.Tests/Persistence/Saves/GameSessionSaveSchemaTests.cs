using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GalaxyCommand.Content;
using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class GameSessionSaveSchemaTests
{
    private static readonly SaveJsonLimits Limits = new(4_194_304, 128, 16_384, 100_000);
    private static readonly GameSessionSaveMetadata Metadata = new(
        Guid.Parse("2b080570-673a-4f85-a0ac-18730f43c612"),
        new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), "schema-test");

    [Theory]
    [InlineData("checkpoint", "$.checkpoint")]
    [InlineData("compatibility", "$.compatibility")]
    [InlineData("saveId", "$.saveId")]
    [InlineData("producer", "$.producer")]
    [InlineData("displayName", "$.displayName")]
    [InlineData("scenario", "$.scenario")]
    public void MissingEnvelopeMemberRejectsBeforeSessionPublication(string member, string path)
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root.Remove(member);
        CheckpointResult<GameSession> result = Restore(root, original);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.Equal(path, result.Failure!.Path);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void UnnamedSaveUsesItsCaptureTimestamp(string? name)
    {
        using GameSession original = Create();
        JsonObject root = Root(original, Metadata with { DisplayName = name });

        Assert.Equal(6, root["schemaVersion"]!.GetValue<int>());
        Assert.Equal(root["capturedAtUtc"]!.GetValue<string>(), root["displayName"]!.GetValue<string>());
    }

    [Fact]
    public void ExplicitSaveNameSurvivesWritingAndReading()
    {
        const string name = "航海 / Alpha 🚀";
        using GameSession original = Create();
        CheckpointResult<InertSaveDocument> encoded = SaveContentTestFixture.Encode(original,
            Metadata with { DisplayName = name }, Limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Path);
        using var bytes = new MemoryStream();
        Assert.True(SaveJsonCodec.Write(bytes, encoded.Value!, Limits).IsSuccess);
        bytes.Position = 0;

        SaveReadResult read = SaveJsonCodec.Read(bytes, Limits, new SaveMigrationRegistry(SaveFormat.CurrentSchemaVersion, []));

        Assert.True(read.IsSuccess, read.Failure?.Path);
        Assert.Equal(name, read.Document!.Root.GetProperty("displayName").GetString());
    }

    [Fact]
    public void DisplayNameUsesExistingStringLimit()
    {
        using GameSession original = Create();
        string name = new('a', Limits.MaximumStringLength + 1);

        CheckpointResult<InertSaveDocument> result = SaveContentTestFixture.Encode(original,
            Metadata with { DisplayName = name }, Limits);

        Assert.Equal("$.displayName", result.Failure?.Path);
    }

    [Fact]
    public void DisplayNameRejectsUnpairedSurrogateBeforeWriting()
    {
        using GameSession original = Create();
        string name = new('\ud800', 1);

        CheckpointResult<InertSaveDocument> result = SaveContentTestFixture.Encode(original,
            Metadata with { DisplayName = name }, Limits);

        Assert.Equal("$.displayName", result.Failure?.Path);
    }

    [Fact]
    public void FileReaderReturnsFailureForInvalidUnicodeInDisplayName()
    {
        const string json = """
            { "format": "galaxy-command-save", "schemaVersion": 6, "displayName": "\uD800" }
            """;
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(json));

        SaveReadResult result = SaveJsonCodec.Read(bytes, Limits, new SaveMigrationRegistry(SaveFormat.CurrentSchemaVersion, []));

        Assert.Equal(SaveFormatFailureKind.InvalidJson, result.Failure?.Kind);
    }

    [Fact]
    public void ExternallyEditedDisplayNameDoesNotChangeRestoredAuthority()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["displayName"] = "航海 / Alpha";

        CheckpointResult<GameSession> result = Restore(root, original);

        Assert.True(result.IsSuccess, result.Failure?.Path);
        using GameSession restored = result.Value!;
        JsonObject restoredRoot = Root(restored);
        Assert.True(JsonNode.DeepEquals(root["checkpoint"], restoredRoot["checkpoint"]));
        Assert.True(JsonNode.DeepEquals(root["compatibility"], restoredRoot["compatibility"]));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    public void InvalidDisplayNameReturnsFieldDiagnostic(string json)
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["displayName"] = JsonNode.Parse(json);

        CheckpointResult<GameSession> result = Restore(root, original);

        Assert.Equal(CheckpointFailureKind.InvalidSchema, result.Failure!.Kind);
        Assert.Equal("$.displayName", result.Failure.Path);
    }

    [Fact]
    public void SchemaFiveIsRejectedByFileReaderAndTypedRestore()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["schemaVersion"] = 5;
        root.Remove("displayName");
        root.Remove("scenario");
        using var bytes = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(root));
        SaveReadResult read = SaveJsonCodec.Read(bytes, Limits, GameSessionSaveCodec.Migrations);
        var document = new InertSaveDocument(5, JsonSerializer.SerializeToElement(root));

        Assert.Equal(SaveFormatFailureKind.UnsupportedSchemaVersion, read.Failure?.Kind);
        Assert.Equal(CheckpointFailureKind.UnsupportedSchemaVersion,
            GameSessionSaveCodec.Restore(document, Limits).Failure?.Kind);
    }

    [Theory]
    [InlineData("[]", "$.scenario")]
    [InlineData("{\"packageId\":\"game.core\"}", "$.scenario.scenarioId")]
    [InlineData("{\"packageId\":\"Game.Core\",\"scenarioId\":\"minimal\"}", "$.scenario.packageId")]
    [InlineData("{\"packageId\":\"game.core\",\"scenarioId\":null}", "$.scenario.scenarioId")]
    public void MalformedScenarioIdentityIsRejected(string json, string path)
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["scenario"] = JsonNode.Parse(json);

        CheckpointResult<GameSession> result = Restore(root, original);

        Assert.Equal(CheckpointFailureKind.InvalidSchema, result.Failure!.Kind);
        Assert.Equal(path, result.Failure.Path);
    }

    [Fact]
    public void EarlierDevelopmentShapeIsRejectedWithoutMigration()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["schemaVersion"] = 6;
        root.Remove("scenario");
        using var bytes = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(root));

        SaveReadResult read = SaveJsonCodec.Read(bytes, Limits, GameSessionSaveCodec.Migrations);
        Assert.True(read.IsSuccess, read.Failure?.Path);
        Assert.Equal(6, read.Document!.SchemaVersion);

        CheckpointResult<SaveEnvelopeMetadata> metadata = GameSessionSaveCodec.ReadMetadata(read.Document, Limits);
        Assert.Equal(CheckpointFailureKind.InvalidSchema, metadata.Failure?.Kind);
        Assert.Equal("$.scenario", metadata.Failure?.Path);
    }

    [Theory]
    [InlineData("engine", "$.checkpoint.engine")]
    [InlineData("cargo", "$.checkpoint.cargo")]
    [InlineData("stations", "$.checkpoint.stations")]
    [InlineData("random", "$.checkpoint.random")]
    public void MissingOwnerNeverUsesConstructorDefaults(string member, string path)
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["checkpoint"]!.AsObject().Remove(member);
        Assert.Equal(path, Restore(root, original).Failure!.Path);
    }

    [Fact]
    public void SaveWithoutAutonomousCargoSelectionRestoresExistingShips()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["checkpoint"]!.AsObject().Remove("autonomousCargoSelection");

        CheckpointResult<GameSession> result = Restore(root, original);

        Assert.True(result.IsSuccess, result.Failure?.Path + ": " + result.Failure?.Message);
        result.Value!.Dispose();
    }

    [Fact]
    public void AutonomousCargoWakeRequiresAnExactAgendaEnvelope()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["checkpoint"]!["autonomousCargoSelection"] = JsonNode.Parse("""
            {
              "ships": [],
              "wake": { "timestamp": "1", "phase": "decision", "creationSequence": "0" }
            }
            """);

        CheckpointResult<GameSession> result = Restore(root, original);

        Assert.Equal(CheckpointFailureKind.InvalidCheckpoint, result.Failure?.Kind);
        Assert.Equal("$.checkpoint.autonomousCargoSelection.wake", result.Failure?.Path);
    }

    [Fact]
    public void AutonomousCargoCursorWithoutAReachableDecisionIsRejected()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["checkpoint"]!["autonomousCargoSelection"] = JsonNode.Parse("""
            {
              "ships": [
                { "ship": "1", "offset": 4, "continueAt": "1", "commitment": null,
                  "reason": "searching", "sourceRevision": "1" }
              ],
              "wake": null
            }
            """);

        CheckpointResult<GameSession> result = Restore(root, original);

        Assert.Equal(CheckpointFailureKind.InvalidCheckpoint, result.Failure?.Kind);
        Assert.Equal("$.checkpoint.autonomousCargoSelection.ships[0].continueAt", result.Failure?.Path);
    }

    [Theory]
    [InlineData("checkpoint")]
    [InlineData("compatibility")]
    public void NullRequiredRootSectionsReturnTypedFailure(string member)
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root[member] = null;
        CheckpointResult<GameSession> result = Restore(root, original);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.Equal("$." + member, result.Failure!.Path);
    }

    [Fact]
    public void InconsistentOwnerAdmissionLeavesOriginalSessionUntouched()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        string before = root.ToJsonString();
        root["checkpoint"]!["control"]!["actors"] = new JsonArray();
        CheckpointResult<GameSession> result = Restore(root, original);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.Equal("$.checkpoint.control.actors", result.Failure!.Path);
        Assert.Equal(CheckpointFailureKind.InvalidCheckpoint, result.Failure.Kind);
        Assert.Equal(before, Root(original).ToJsonString());
    }

    [Fact]
    public void CompatibilityManifestMustMatchCheckpointPolicies()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["compatibility"]!["runtimePolicies"]!["factRetentionCapacity"] = 99;
        Assert.Equal("$.compatibility.runtimePolicies", Restore(root, original).Failure!.Path);
    }

    [Fact]
    public void ExternalPropertyReorderingDoesNotChangeCanonicalAuthority()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        string expected = root.ToJsonString();
        JsonObject checkpoint = root["checkpoint"]!.AsObject();
        JsonObject reordered = new();
        foreach (var property in checkpoint.Reverse()) reordered.Add(property.Key, property.Value?.DeepClone());
        root["checkpoint"] = reordered;
        using GameSession restored = Restore(root, original).Value!;
        Assert.NotNull(restored);
        Assert.Equal(expected, Root(restored).ToJsonString());
    }

    [Fact]
    public void RuntimePolicyMismatchRejectsBeforeRuntimeConstruction()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["checkpoint"]!["runtimePolicies"]!["navigation"]!["behaviorVersion"] = 999;
        root["compatibility"]!["runtimePolicies"]!["navigation"]!["behaviorVersion"] = 999;
        CheckpointResult<GameSession> result = Restore(root, original);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
        Assert.StartsWith("$.checkpoint.runtimePolicies", result.Failure!.Path, StringComparison.Ordinal);
        Assert.Equal(CheckpointFailureKind.IncompatibleRuntimePolicy, result.Failure.Kind);
    }

    [Fact]
    public void TypedReaderHonorsGenericResourceLimits()
    {
        using GameSession original = Create();
        InertSaveDocument document = SaveContentTestFixture.Encode(original, Metadata, Limits).Value!;
        var small = new SaveJsonLimits(128, 128, 16_384, 100_000);
        Assert.False(SaveContentTestFixture.Restore(document, small, original).IsSuccess);
    }

    [Fact]
    public void ContentKeysUseValidatedExternalIdentity()
    {
        var codec = new CheckpointValueCodec();
        QualifiedContentKey key = QualifiedContentKey.Create("test.save", "cargo", "ore");
        Assert.Equal("test.save/cargo/ore", codec.Encode(key).GetString());
        Assert.Equal(key, codec.Decode<QualifiedContentKey>(codec.Encode(key)));
        using JsonDocument invalid = JsonDocument.Parse("\"Invalid/key\"");
        Assert.Throws<CheckpointJsonException>(() => codec.Decode<QualifiedContentKey>(invalid.RootElement));
    }

    [Fact]
    public void DictionaryEncodingUsesNumericDomainOrderAndRejectsDuplicateKeys()
    {
        var codec = new CheckpointValueCodec();
        codec.Scalar<MaterialId>("Value");
        codec.Scalar<Quantity>("Units");
        var source = new Dictionary<MaterialId, Quantity>
        {
            [new(10)] = new(2), [new(2)] = new(3),
        };
        JsonElement encoded = codec.Encode(source);
        Assert.Equal("2", encoded[0].GetProperty("key").GetString());
        Assert.Equal(source[new(10)], codec.Decode<IReadOnlyDictionary<MaterialId, Quantity>>(encoded)[new(10)]);
        using JsonDocument duplicate = JsonDocument.Parse("[{\"key\":\"2\",\"value\":\"1\"},{\"key\":\"2\",\"value\":\"4\"}]");
        Assert.Equal("$[1].key", Assert.Throws<CheckpointJsonException>(() =>
            codec.Decode<IReadOnlyDictionary<MaterialId, Quantity>>(duplicate.RootElement)).Path);
    }

    [Fact]
    public void FailureKindsDistinguishWireSchemaFromUnsupportedVersions()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["checkpoint"]!["engine"]!["agenda"]!["currentTime"] = 0;
        Assert.Equal(CheckpointFailureKind.InvalidSchema, Restore(root, original).Failure!.Kind);
        root["schemaVersion"] = SaveFormat.CurrentSchemaVersion + 1;
        var future = new InertSaveDocument(SaveFormat.CurrentSchemaVersion + 1,
            JsonSerializer.SerializeToElement(root));
        Assert.Equal(CheckpointFailureKind.UnsupportedSchemaVersion,
            GameSessionSaveCodec.Restore(future, Limits).Failure!.Kind);
    }

    [Theory]
    [InlineData("2020-01-01T00:00:00+00:00")]
    [InlineData("2020-01-01t00:00:00z")]
    public void Rfc3339UtcMetadataAcceptsEquivalentExternalSpellings(string timestamp)
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        root["capturedAtUtc"] = timestamp;
        CheckpointResult<GameSession> result = Restore(root, original);
        Assert.True(result.IsSuccess, result.Failure?.Path);
        result.Value!.Dispose();
    }

    [Fact]
    public void UnknownMemberDiagnosticsDoNotEchoUnboundedOrNonSchemaKeys()
    {
        using GameSession original = Create();
        JsonObject root = Root(original);
        string arbitraryKey = new('x', 512);
        root[arbitraryKey] = true;
        CheckpointResult<GameSession> result = Restore(root, original);
        Assert.False(result.IsSuccess);
        Assert.Equal("$", result.Failure!.Path);
        Assert.DoesNotContain(arbitraryKey, result.Failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidShapesAnywhereInPopulatedSaveReturnTypedRejections()
    {
        using GameSession original = Create();
        original.SubmitCommand(GameSessionTestFixture.Player, new MoveShipCommand(GameSessionTestFixture.Ship,
            GameSessionTestFixture.Destination(100, 0), OrderPlacement.ReplaceAll));
        JsonObject root = Root(original);
        foreach (string path in ShapePaths(root))
        {
            JsonObject altered = root.DeepClone().AsObject();
            JsonNode node = altered;
            foreach (string part in path.Split('/').Skip(1))
                node = node is JsonArray array ? array[int.Parse(part, System.Globalization.CultureInfo.InvariantCulture)]! : node[part]!;
            node.ReplaceWith<JsonNode>(node is JsonObject ? new JsonArray() : new JsonObject());
            CheckpointResult<GameSession> result = Restore(altered, original);
            Assert.False(result.IsSuccess, path);
            Assert.NotNull(result.Failure);
            Assert.Null(result.Value);
        }
    }

    /// <summary>Enumerates populated structural positions without assuming any specific owner data shape.</summary>
    private static IEnumerable<string> ShapePaths(JsonNode node, string prefix = "")
    {
        if (prefix.Length > 0) yield return prefix;
        if (node is JsonObject obj)
        {
            foreach (var child in obj)
                if (child.Value is not null)
                    foreach (string path in ShapePaths(child.Value, prefix + "/" + child.Key)) yield return path;
        }
        else if (node is JsonArray array)
        {
            for (int index = 0; index < array.Count; index++)
                if (array[index] is { } child)
                    foreach (string path in ShapePaths(child, prefix + "/" + index)) yield return path;
        }
    }

    [Fact]
    public void CallerDepthLimitAppliesToEncodingAndDirectInertAdmission()
    {
        using GameSession original = Create();
        InertSaveDocument valid = SaveContentTestFixture.Encode(original, Metadata, Limits).Value!;
        var shallow = new SaveJsonLimits(4_194_304, 2, 16_384, 100_000);
        Assert.False(SaveContentTestFixture.Encode(original, Metadata, shallow).IsSuccess);
        Assert.False(SaveContentTestFixture.Restore(valid, shallow, original).IsSuccess);
    }

    private static GameSession Create() => GameSessionTestFixture.Create(navigation:
        new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));

    private static JsonObject Root(GameSession session, GameSessionSaveMetadata? metadata = null)
    {
        CheckpointResult<InertSaveDocument> encoded = SaveContentTestFixture.Encode(session, metadata ?? Metadata, Limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Path + ": " + encoded.Failure?.Message);
        return JsonNode.Parse(encoded.Value!.Root.GetRawText())!.AsObject();
    }

    private static CheckpointResult<GameSession> Restore(JsonObject root, GameSession original) => SaveContentTestFixture.Restore(
        new InertSaveDocument(SaveFormat.CurrentSchemaVersion, JsonSerializer.SerializeToElement(root)), Limits, original);
}
