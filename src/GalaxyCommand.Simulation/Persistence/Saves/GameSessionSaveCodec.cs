using System.Globalization;
using System.Text.Json;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

internal sealed record GameSessionSaveMetadata(Guid SaveId, DateTimeOffset CapturedAtUtc, string Producer,
    string? DisplayName = null);

internal sealed record SaveEnvelopeMetadata(Guid SaveId, string CapturedAtUtc, string DisplayName,
    StaticScenarioIdentity? ScenarioIdentity, PackageVersion? RecordedScenarioPackageVersion);

/// <summary>
/// Connects the bounded reference-only save format to current owner checkpoints.
/// </summary>
internal static class GameSessionSaveCodec
{
    private static readonly CheckpointValueCodec Values = CreateValues();
    internal static SaveMigrationRegistry Migrations { get; } = new(SaveFormat.CurrentSchemaVersion, []);

    /// <summary>
    /// Encodes every current owner with explicit envelope metadata. This captures
    /// inert authority only; runtime admission still requires isolated restore.
    /// </summary>
    internal static CheckpointResult<InertSaveDocument> Encode(GameSessionCheckpoint checkpoint,
        GameSessionSaveMetadata metadata, SaveJsonLimits limits, SaveContentContext? content = null)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(limits);
        if (metadata.CapturedAtUtc.Offset != TimeSpan.Zero || string.IsNullOrWhiteSpace(metadata.Producer))
            return Reject<InertSaveDocument>("$", "UTC capture time and producer identity are required.");
        string capturedAtUtc = metadata.CapturedAtUtc.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        string displayName = string.IsNullOrWhiteSpace(metadata.DisplayName) ? capturedAtUtc : metadata.DisplayName;
        if (displayName.Length > limits.MaximumStringLength)
            return Reject<InertSaveDocument>("$.displayName", "The save display name exceeds the configured string length limit.");
        if (!SaveJsonCodec.CanEncodeUtf8(displayName))
            return Reject<InertSaveDocument>("$.displayName", "The save display name must be valid Unicode.");
        if (content is null && checkpoint.AuthoredContent is { } authored)
            content = new SaveContentContext(authored, checkpoint);
        if (content is null)
            return Reject<InertSaveDocument>("$.compatibility.content", "A resolved content context is required.",
                CheckpointFailureKind.IncompatibleContent);
        try
        {
            var references = new SaveContentReferences(content);
            JsonElement state = Values.WithContent(references).Encode(checkpoint);
            references.TrackOwnerReferences(checkpoint);
            SaveContentInventory inventory = SaveContentInventory.Create(content.Content.Catalog, references.Roots);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { MaxDepth = 256 }))
            {
                writer.WriteStartObject();
                writer.WriteString("format", SaveFormat.Discriminator);
                writer.WriteNumber("schemaVersion", SaveFormat.CurrentSchemaVersion);
                writer.WriteString("saveId", metadata.SaveId.ToString("D", CultureInfo.InvariantCulture));
                writer.WriteString("capturedAtUtc", capturedAtUtc);
                writer.WriteString("displayName", displayName);
                writer.WriteString("producer", metadata.Producer);
                writer.WritePropertyName("scenario");
                Values.Encode(checkpoint.AuthoredContent?.ScenarioIdentity).WriteTo(writer);
                writer.WriteStartObject("compatibility");
                writer.WritePropertyName("runtimePolicies");
                state.GetProperty("runtimePolicies").WriteTo(writer);
                writer.WritePropertyName("content");
                inventory.Write(writer);
                writer.WritePropertyName("materialBindings");
                Values.Encode(content.Content.Materials).WriteTo(writer);
                writer.WritePropertyName("systemBindings");
                Values.Encode(content.Content.Systems).WriteTo(writer);
                writer.WriteEndObject();
                writer.WritePropertyName("checkpoint"); state.WriteTo(writer);
                writer.WriteEndObject();
            }
            using JsonDocument root = JsonDocument.Parse(stream.ToArray(), new JsonDocumentOptions { MaxDepth = 256 });
            var document = new InertSaveDocument(SaveFormat.CurrentSchemaVersion, root.RootElement);
            using var bounded = new MemoryStream();
            SaveWriteResult validation = SaveJsonCodec.Write(bounded, document, TypedLimits(limits));
            return validation.IsSuccess ? CheckpointResult<InertSaveDocument>.Success(document)
                : Reject<InertSaveDocument>(validation.Failure!.Path, validation.Failure.Message, FormatKind(validation.Failure.Kind));
        }
        catch (CheckpointJsonException error)
        {
            bool compatibilityFailure = error.Path.StartsWith("$.compatibility", StringComparison.Ordinal);
            string path = compatibilityFailure || error.Path.StartsWith("$.checkpoint.", StringComparison.Ordinal)
                ? error.Path : "$.checkpoint" + error.Path[1..];
            return Reject<InertSaveDocument>(path,
                error.Message, compatibilityFailure ? CheckpointFailureKind.IncompatibleContent : CheckpointFailureKind.InvalidSchema);
        }
    }

    /// <summary>
    /// Validates the current envelope and inert owner sections without publishing a session.
    /// Every optional owner must be explicitly present, using null only where its contract permits.
    /// </summary>
    internal static CheckpointResult<GameSessionCheckpoint> Decode(InertSaveDocument document, SaveJsonLimits limits,
        SaveContentContext? content = null)
    {
        CheckpointResult<SaveEnvelope> envelope = ReadEnvelope(document, limits);
        return envelope.IsSuccess ? Decode(envelope.Value!, content)
            : CheckpointResult<GameSessionCheckpoint>.Rejected(envelope.Failure!);
    }

    /// <summary>Consumes a validated envelope and verifies exact content reachability before owner admission.</summary>
    private static CheckpointResult<GameSessionCheckpoint> Decode(SaveEnvelope envelope, SaveContentContext? content)
    {
        if (content is null)
            return Reject<GameSessionCheckpoint>("$.compatibility.content", "A resolved content context is required.",
                CheckpointFailureKind.IncompatibleContent);
        JsonElement compatibility = envelope.Compatibility;
        try
        {
            var references = new SaveContentReferences(content);
            CheckpointValueCodec values = Values.WithContent(references);
            GameSessionCheckpoint checkpoint;
            try { checkpoint = values.Decode<GameSessionCheckpoint>(envelope.Checkpoint); }
            catch (CheckpointJsonException error)
            { return Reject<GameSessionCheckpoint>("$.checkpoint" + error.Path[1..], error.Message); }
            RuntimePolicyManifestCheckpoint policies;
            try { policies = values.Decode<RuntimePolicyManifestCheckpoint>(compatibility.GetProperty("runtimePolicies")); }
            catch (CheckpointJsonException error)
            { return Reject<GameSessionCheckpoint>("$.compatibility.runtimePolicies" + error.Path[1..], error.Message); }
            if (values.Encode(policies).GetRawText() != values.Encode(checkpoint.RuntimePolicies).GetRawText())
                return Reject<GameSessionCheckpoint>("$.compatibility.runtimePolicies", "Runtime compatibility policies disagree with checkpoint authority.");
            RequireBindings(compatibility, "materialBindings", content.Content.Materials);
            RequireBindings(compatibility, "systemBindings", content.Content.Systems);
            references.TrackOwnerReferences(checkpoint);
            try { envelope.Inventory.RequireCompatible(SaveContentInventory.Create(content.Content.Catalog, references.Roots)); }
            catch (CheckpointJsonException error)
            { return Reject<GameSessionCheckpoint>(error.Path, error.Message, CheckpointFailureKind.IncompatibleContent); }
            return CheckpointResult<GameSessionCheckpoint>.Success(checkpoint with
            {
                AuthoredContent = content.Content with { ScenarioIdentity = envelope.Metadata.ScenarioIdentity },
            });
        }
        catch (CheckpointJsonException error) { return Reject<GameSessionCheckpoint>(error.Path, error.Message); }
        catch (InvalidOperationException) { return Reject<GameSessionCheckpoint>("$", "Invalid typed save envelope."); }
    }

    /// <summary>
    /// Resolves only package identities recorded in the save through the trusted host registry and restores
    /// one validated session. Scenario documents are outside continuation admission.
    /// </summary>
    internal static CheckpointResult<GameSession> RestoreFromPackages(InertSaveDocument document, SaveJsonLimits limits,
        IReadOnlyDictionary<PackageId, string> packageDirectories, int maximumDegreeOfParallelism = 1,
        InteractionBatchExecution? interactionExecution = null)
    {
        ArgumentNullException.ThrowIfNull(packageDirectories);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumDegreeOfParallelism);
        CheckpointResult<SaveEnvelope> read = ReadEnvelope(document, limits);
        if (!read.IsSuccess) return CheckpointResult<GameSession>.Rejected(read.Failure!);
        SaveEnvelope envelope = read.Value!;

        SavedDefinitionSelection selection;
        try { selection = SavedDefinitionSelection.Read(envelope.Checkpoint, envelope.Compatibility, Values); }
        catch (CheckpointJsonException error)
        { return Reject<GameSession>(error.Path, error.Message); }

        var options = new ContentValidationOptions(ContentJsonLimits.ProductionDefaults,
            StaticNewGameLoader.SupportedKinds, maximumDegreeOfParallelism);
        CheckpointResult<ResolvedContentSet> resolved = SavedPackageCatalog.Resolve(
            envelope.Inventory.PackageIds, packageDirectories, options);
        if (resolved.Failure is { } packageFailure)
            return CheckpointResult<GameSession>.Rejected(envelope.Inventory.WithRecordedVersion(packageFailure));
        ResolvedContentSet catalog = resolved.Value!;
        if (envelope.Inventory.FindCatalogFailure(catalog) is { } compatibilityFailure)
            return CheckpointResult<GameSession>.Rejected(compatibilityFailure);

        CheckpointResult<ResolvedSavedDefinitions> definitions = StaticNewGameLoader.ResolveSavedDefinitions(catalog, selection);
        if (definitions.Failure is { } definitionFailure)
            return CheckpointResult<GameSession>.Rejected(envelope.Inventory.WithRecordedVersion(definitionFailure));
        ResolvedSavedDefinitions prepared = definitions.Value!;
        CheckpointResult<GameSessionCheckpoint> decoded = Decode(envelope, CreateContentContext(catalog, selection, prepared));
        return decoded.IsSuccess
            ? Admit(decoded.Value!, prepared.Physical, prepared.Materials, interactionExecution, prepared.Dialogue)
            : CheckpointResult<GameSession>.Rejected(decoded.Failure!);
    }

    /// <summary>Freezes typed definition inputs without creating a new game or copying any live owner.</summary>
    private static SaveContentContext CreateContentContext(ResolvedContentSet catalog, SavedDefinitionSelection selection,
        ResolvedSavedDefinitions definitions)
    {
        StandingPolicy standing = definitions.StandingPolicy;
        return new SaveContentContext(
            new AuthoredSaveContent(catalog, selection.Ships, selection.Principals, selection.StandingPolicy,
                selection.Materials, selection.Systems),
            definitions.Ships.Select(RuntimePolicyManifest.CaptureShipDesign).ToArray(),
            definitions.Sensors.Select(sensor => new SensorDeployableDefinitionCheckpoint(sensor.Key, sensor.Name,
                sensor.Physical.CapacityCost, sensor.DeploymentRangeUnits, sensor.SensorRadiusUnits)).ToArray(),
            definitions.CargoPolicy is { } cargo ? RuntimePolicyManifest.CaptureCargoPolicy(cargo) : null,
            definitions.Principals.Select(principal => new RelationshipPrincipalCheckpoint(principal.Id,
                principal.ContentId.Value, principal.Name)).ToArray(),
            new RelationshipStandingPolicyCheckpoint(standing.Id.Value, standing.Minimum, standing.Maximum,
                standing.Initial, standing.AdversarialThreshold, standing.NeutralThreshold, standing.FavorableThreshold,
                standing.AlliedThreshold),
            definitions.Stations, definitions.Materials, definitions.StationLossPolicy);
    }

    internal static CheckpointResult<SaveEnvelopeMetadata> ReadMetadata(InertSaveDocument document, SaveJsonLimits limits)
    {
        CheckpointResult<SaveEnvelope> result = ReadEnvelope(document, limits);
        return result.IsSuccess ? CheckpointResult<SaveEnvelopeMetadata>.Success(result.Value!.Metadata)
            : CheckpointResult<SaveEnvelopeMetadata>.Rejected(result.Failure!);
    }

    private sealed record SaveEnvelope(JsonElement Checkpoint, JsonElement Compatibility, SaveContentInventory Inventory,
        SaveEnvelopeMetadata Metadata);

    /// <summary>Applies the same bounds and envelope checks before either restore path consults content.</summary>
    private static CheckpointResult<SaveEnvelope> ReadEnvelope(InertSaveDocument document, SaveJsonLimits limits)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(limits);
        using var bytes = new MemoryStream();
        SaveWriteResult validation = SaveJsonCodec.Write(bytes, document, TypedLimits(limits));
        if (!validation.IsSuccess)
            return Reject<SaveEnvelope>(validation.Failure!.Path, validation.Failure.Message, FormatKind(validation.Failure.Kind));
        try
        {
            JsonElement root = document.Root;
            CheckpointValueCodec.RequireMembers(root,
                ["format", "schemaVersion", "saveId", "capturedAtUtc", "displayName", "producer", "scenario", "compatibility", "checkpoint"], "$");
            string? saveId = root.GetProperty("saveId").GetString();
            if (!Guid.TryParseExact(saveId, "D", out Guid id) || id.ToString("D", CultureInfo.InvariantCulture) != saveId)
                return Reject<SaveEnvelope>("$.saveId", "A lowercase canonical save UUID is required.");
            string? capturedAtUtc = root.GetProperty("capturedAtUtc").GetString();
            if (capturedAtUtc is null || !IsUtcTimestamp(capturedAtUtc))
                return Reject<SaveEnvelope>("$.capturedAtUtc", "An RFC 3339 UTC capture timestamp is required.");
            JsonElement name = root.GetProperty("displayName");
            string? displayName = name.ValueKind == JsonValueKind.String ? name.GetString() : null;
            if (string.IsNullOrWhiteSpace(displayName))
                return Reject<SaveEnvelope>("$.displayName", "A nonblank save display name is required.");
            if (string.IsNullOrWhiteSpace(root.GetProperty("producer").GetString()))
                return Reject<SaveEnvelope>("$.producer", "A producer identity is required.");
            JsonElement scenario = root.GetProperty("scenario");
            StaticScenarioIdentity? scenarioIdentity = scenario.ValueKind == JsonValueKind.Null ? null
                : Values.Decode<StaticScenarioIdentity>(scenario, "$.scenario");
            JsonElement compatibility = root.GetProperty("compatibility");
            CheckpointValueCodec.RequireMembers(compatibility,
                ["runtimePolicies", "content", "materialBindings", "systemBindings"], "$.compatibility");
            SaveContentInventory inventory = SaveContentInventory.Read(compatibility.GetProperty("content"));
            PackageVersion? scenarioPackageVersion = scenarioIdentity is null ? null : inventory.VersionOf(scenarioIdentity.PackageId);
            return CheckpointResult<SaveEnvelope>.Success(new(root.GetProperty("checkpoint"), compatibility, inventory,
                new SaveEnvelopeMetadata(id, capturedAtUtc, displayName, scenarioIdentity, scenarioPackageVersion)));
        }
        catch (CheckpointJsonException error) { return Reject<SaveEnvelope>(error.Path, error.Message); }
        catch (InvalidOperationException) { return Reject<SaveEnvelope>("$", "Invalid typed save envelope."); }
    }

    /// <summary>
    /// Admits all decoded owners privately using current explicit content dependencies.
    /// Failure never returns a partial session or mutates an existing session.
    /// Host worker tuning is supplied outside the document and cannot alter authority.
    /// </summary>
    internal static CheckpointResult<GameSession> Restore(InertSaveDocument document, SaveJsonLimits limits,
        SaveContentContext? content = null, PhysicalDefinitionCatalog? definitions = null,
        MaterialInventoryCompatibilityMap? materialCompatibility = null,
        InteractionBatchExecution? interactionExecution = null, DialogueDefinitionCatalog? dialogueDefinitions = null)
    {
        CheckpointResult<GameSessionCheckpoint> decoded = Decode(document, limits, content);
        return decoded.IsSuccess ? Admit(decoded.Value!, definitions, materialCompatibility, interactionExecution, dialogueDefinitions)
            : CheckpointResult<GameSession>.Rejected(decoded.Failure!);
    }

    /// <summary>Constructs owners privately using the same domain validation for both content sources.</summary>
    private static CheckpointResult<GameSession> Admit(GameSessionCheckpoint checkpoint, PhysicalDefinitionCatalog? definitions,
        MaterialInventoryCompatibilityMap? materialCompatibility, InteractionBatchExecution? interactionExecution,
        DialogueDefinitionCatalog? dialogueDefinitions)
    {
        if (definitions is null && materialCompatibility is not null)
            return Reject<GameSession>("$.compatibility", "Material compatibility requires current physical definitions.", CheckpointFailureKind.IncompatibleContent);
        try
        {
            CheckpointResult<GameSession> admitted = dialogueDefinitions is not null
                ? GameSession.RestoreCheckpoint(checkpoint, definitions, materialCompatibility, interactionExecution, dialogueDefinitions)
                : definitions is null
                ? interactionExecution is null ? GameSession.RestoreCheckpoint(checkpoint)
                    : GameSession.RestoreCheckpoint(checkpoint, interactionExecution)
                : materialCompatibility is null
                    ? interactionExecution is null ? GameSession.RestoreCheckpoint(checkpoint, definitions)
                        : GameSession.RestoreCheckpoint(checkpoint, definitions, interactionExecution)
                    : interactionExecution is null ? GameSession.RestoreCheckpoint(checkpoint, definitions, materialCompatibility)
                        : GameSession.RestoreCheckpoint(checkpoint, definitions, materialCompatibility, interactionExecution);
            if (admitted.Failure is { } failure && failure.Path.StartsWith("$.checkpoint.runtimePolicies", StringComparison.Ordinal))
                return CheckpointResult<GameSession>.Rejected(failure with { Kind = CheckpointFailureKind.IncompatibleRuntimePolicy });
            return admitted;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException)
        {
            // Owner constructors remain isolated; never echo values or internal exception details.
            return Reject<GameSession>("$.checkpoint", "Authoritative checkpoint restoration failed.", CheckpointFailureKind.InvalidCheckpoint);
        }
        catch (Exception error) when (error is NullReferenceException or IndexOutOfRangeException or NotSupportedException or InvalidCastException)
        {
            return Reject<GameSession>("$.checkpoint", "Unexpected checkpoint restoration failure.", CheckpointFailureKind.UnexpectedFailure);
        }
    }

    /// <summary>Accepts RFC 3339 UTC spellings without letting display metadata select local time.</summary>
    private static bool IsUtcTimestamp(string? value)
    {
        if (value is null) return false;
        string utc = value.EndsWith("+00:00", StringComparison.Ordinal) ? value[..^6] + "Z" : value;
        utc = utc.Replace('t', 'T').Replace('z', 'Z');
        return DateTimeOffset.TryParseExact(utc,
            ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _);
    }

    /// <summary>Applies the typed schema's recursion ceiling before traversing even caller-created inert documents.</summary>
    private static SaveJsonLimits TypedLimits(SaveJsonLimits limits) => new(limits.MaximumDocumentBytes,
        Math.Min(limits.MaximumDepth, 128), limits.MaximumStringLength, limits.MaximumContainerEntries);

    /// <summary>Requires explicit saved identities to match the supplied definition context.</summary>
    private static void RequireBindings<TKey, TValue>(JsonElement compatibility, string member,
        IReadOnlyDictionary<TKey, TValue> expected) where TKey : notnull
    {
        string path = "$.compatibility." + member;
        IReadOnlyDictionary<TKey, TValue> actual;
        try { actual = Values.Decode<IReadOnlyDictionary<TKey, TValue>>(compatibility.GetProperty(member)); }
        catch (CheckpointJsonException error)
        { throw new CheckpointJsonException(path + error.Path[1..], error.Message); }
        if (Values.Encode(actual).GetRawText() != Values.Encode(expected).GetRawText())
            throw new CheckpointJsonException(path, "Saved identity bindings disagree with the supplied content context.");
    }

    private static CheckpointValueCodec CreateValues()
    {
        var codec = new CheckpointValueCodec();
        CheckpointJsonContracts.Register(codec);
        codec.Object<SaveContentReferences.ShipReference>(["Id", "Key", "ManeuverBehaviorVersion"]);
        codec.Object<SaveContentReferences.PrincipalReference>(["Id", "Key"]);
        codec.Object<SaveContentReferences.CargoReference>(["Key", "GenerationBehaviorVersion",
            "MergeBehaviorVersion", "OrderingBehaviorVersion", "DurationBehaviorVersion"]);
        codec.Object<SaveContentReferences.StationLossReference>(["Key", "BehaviorVersion"]);
        codec.Object<StaticScenarioIdentity>(["PackageId", "ScenarioId"]);
        return codec;
    }

    private static CheckpointResult<T> Reject<T>(string path, string message,
        CheckpointFailureKind kind = CheckpointFailureKind.InvalidSchema) where T : class =>
        CheckpointResult<T>.Rejected(new CheckpointValidationFailure(path, message, kind));

    private static CheckpointFailureKind FormatKind(SaveFormatFailureKind kind) =>
        kind == SaveFormatFailureKind.UnsupportedSchemaVersion
            ? CheckpointFailureKind.UnsupportedSchemaVersion : CheckpointFailureKind.InvalidSchema;
}
