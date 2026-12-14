using System.Collections.ObjectModel;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>
/// Presentation-only authored position for one static scenario system. These
/// coordinates never enter simulation authority, checkpoints, or saves.
/// </summary>
public sealed record StaticGalaxyLayoutEntry(SystemId SystemId, decimal X, decimal Y);

/// <summary>
/// Returns either one fully composed clean-session setup or stable content
/// diagnostics. A rejected load never exposes a partial setup.
/// </summary>
public sealed class StaticNewGameLoadResult
{
    private StaticNewGameLoadResult(
        GameSessionSetup? setup,
        ResolvedContentSet? content,
        IEnumerable<StaticGalaxyLayoutEntry>? galaxyLayout,
        IEnumerable<ContentDiagnostic> diagnostics)
    {
        Setup = setup;
        Content = content;
        GalaxyLayout = galaxyLayout is null
            ? null
            : Array.AsReadOnly(galaxyLayout.ToArray());
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    /// <summary>Gets whether both content admission and setup composition succeeded.</summary>
    public bool IsSuccess => Setup is not null;

    /// <summary>Gets the complete setup, or <see langword="null"/> after rejection.</summary>
    public GameSessionSetup? Setup { get; }

    /// <summary>Gets the resolved content retained by the new session boundary.</summary>
    public ResolvedContentSet? Content { get; }

    /// <summary>
    /// Gets the complete presentation-only galaxy layout, or
    /// <see langword="null"/> after rejection.
    /// </summary>
    public ReadOnlyCollection<StaticGalaxyLayoutEntry>? GalaxyLayout { get; }

    /// <summary>Gets deterministic diagnostics when no setup was published.</summary>
    public ReadOnlyCollection<ContentDiagnostic> Diagnostics { get; }

    internal static StaticNewGameLoadResult Accepted(
        GameSessionSetup setup,
        ResolvedContentSet content,
        IEnumerable<StaticGalaxyLayoutEntry> galaxyLayout) =>
        new(setup, content, galaxyLayout, []);

    internal static StaticNewGameLoadResult Rejected(
        IEnumerable<ContentDiagnostic> diagnostics) =>
        new(null, null, null, diagnostics);
}

/// <summary>Selects the approved built-in package and minimal static scenario.</summary>
public static class BuiltInNewGame
{
    private const string CorePackageDirectoryName = "galaxy-command.core";

    public static PackageId ScenarioPackageId { get; } = PackageId.Create(CorePackageDirectoryName);

    public static LocalContentId ScenarioId { get; } = LocalContentId.Create("minimal");

    /// <summary>
    /// Loads the shipped core package beneath an explicit built-in content
    /// directory. The caller still owns runtime-only seed and retention policy.
    /// </summary>
    public static StaticNewGameLoadResult Load(
        string builtInContentDirectory,
        RandomRootSeed randomRootSeed,
        int factRetentionCapacity,
        int maximumDegreeOfParallelism)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(builtInContentDirectory);
        return StaticNewGameLoader.Load(
            [Path.Combine(builtInContentDirectory, CorePackageDirectoryName)],
            ScenarioPackageId,
            ScenarioId,
            randomRootSeed,
            factRetentionCapacity,
            maximumDegreeOfParallelism);
    }
}

/// <summary>
/// Admits selected disk packages through the production content pipeline and
/// composes one approved static scenario into clean simulation setup state.
/// </summary>
public static partial class StaticNewGameLoader
{
    private const string PrincipalKind = "principal";
    private const string ShipDesignKind = "ship-design";
    private const string StandingPolicyKind = "standing-policy";
    private const string SensorDeployableKind = "sensor-deployable";
    private const string CargoPolicyKind = "cargo-policy";

    internal static ContentKindRegistry SupportedKinds { get; } = new(
        [
            ContentKind.Create(PrincipalKind),
            ContentKind.Create(ShipDesignKind),
            ContentKind.Create(StandingPolicyKind),
            ContentKind.Create(SensorDeployableKind),
            ContentKind.Create(CargoPolicyKind),
            ContentKind.Create("station"),
            ContentKind.Create("station-module"),
            ContentKind.Create("material"),
            ContentKind.Create("station-storage-loss-policy"),
            ContentKind.Create("dialogue"),
            ContentKind.Create(DialogueContentLoader.ContactProfileKind),
        ]);

    /// <summary>
    /// Loads all selected packages, resolves the named scenario, and maps
    /// scenario-local string identities to typed runtime IDs in canonical
    /// ordinal order. Caller-owned runtime policy supplies the random root and
    /// fact-retention capacity rather than authored content.
    /// </summary>
    public static StaticNewGameLoadResult Load(
        IEnumerable<string> packageDirectories,
        PackageId scenarioPackageId,
        LocalContentId scenarioId,
        RandomRootSeed randomRootSeed,
        int factRetentionCapacity,
        int maximumDegreeOfParallelism,
        ISpatialNavigationPlanner? navigation = null)
    {
        ArgumentNullException.ThrowIfNull(packageDirectories);
        ArgumentNullException.ThrowIfNull(scenarioPackageId);
        ArgumentNullException.ThrowIfNull(scenarioId);
        ArgumentNullException.ThrowIfNull(randomRootSeed);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(factRetentionCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumDegreeOfParallelism);

        ContentValidationResult validation = ContentPipeline.Validate(
            packageDirectories,
            new ContentValidationOptions(
                ContentJsonLimits.ProductionDefaults,
                SupportedKinds,
                maximumDegreeOfParallelism));
        if (!validation.IsSuccess)
        {
            return StaticNewGameLoadResult.Rejected(validation.Diagnostics);
        }

        ResolvedContentSet content = validation.Content!;
        DialogueContentLoadResult dialogue = DialogueContentLoader.Load(content.Catalog);
        if (!dialogue.IsSuccess) return StaticNewGameLoadResult.Rejected(dialogue.Diagnostics);
        StaticScenarioSource? scenario = content.Scenarios.SingleOrDefault(
            candidate => candidate.PackageId == scenarioPackageId && candidate.Id == scenarioId);
        if (scenario is null)
        {
            return StaticNewGameLoadResult.Rejected(
                [Diagnostic(scenarioPackageId.Value, $"scenario/{scenarioId}", "The selected static scenario does not exist.")]);
        }

        List<ContentDiagnostic> diagnostics = [];
        GameSessionSetup? setup = Compose(
            content,
            dialogue.Catalog!,
            ExpandScenarioReferences(content.Catalog, scenario),
            randomRootSeed,
            factRetentionCapacity,
            diagnostics,
            navigation,
            out ReadOnlyCollection<StaticGalaxyLayoutEntry> galaxyLayout);
        return setup is null
            ? StaticNewGameLoadResult.Rejected(diagnostics)
            : StaticNewGameLoadResult.Accepted(setup, content, galaxyLayout);
    }

    /// <summary>
    /// Maps only the approved initial static-scenario vocabulary and preserves
    /// the all-or-nothing boundary when any authored value is malformed.
    /// </summary>
    private static GameSessionSetup? Compose(
        ResolvedContentSet content,
        DialogueDefinitionCatalog dialogueDefinitions,
        StaticScenarioSource scenario,
        RandomRootSeed randomRootSeed,
        int factRetentionCapacity,
        List<ContentDiagnostic> diagnostics,
        ISpatialNavigationPlanner? navigation,
        out ReadOnlyCollection<StaticGalaxyLayoutEntry> galaxyLayout)
    {
        ResolvedContentCatalog catalog = content.Catalog;
        galaxyLayout = Array.AsReadOnly(Array.Empty<StaticGalaxyLayoutEntry>());
        string source = $"{scenario.PackageId}/scenario/{scenario.Id}";
        bool declaresConnectorTopology =
            scenario.Values.Properties.ContainsKey("connectorEndpoints")
            || scenario.Values.Properties.ContainsKey("transitConnections");
        string[] scenarioProperties = declaresConnectorTopology
            ? ["connectorEndpoints", "galaxyLayout", "playerCommandSource", "playerPrincipal", "ships", "standingPolicy", "systems", "transitConnections"]
            : ["galaxyLayout", "playerCommandSource", "playerPrincipal", "ships", "standingPolicy", "systems"];
        if (scenario.Values.Properties.ContainsKey("cargoPolicy"))
            scenarioProperties = [.. scenarioProperties, "cargoPolicy"];
        if (scenario.Values.Properties.ContainsKey("stationRuntime"))
            scenarioProperties = [.. scenarioProperties, "stationRuntime"];
        if (scenario.Values.Properties.ContainsKey("startingStations"))
            scenarioProperties = [.. scenarioProperties, "startingStations"];
        if (!TryObjectProperties(
                scenario.Values,
                scenarioProperties,
                source,
                "$scenario.values",
                diagnostics))
        {
            return null;
        }

        Dictionary<QualifiedContentKey, PrincipalDefinition> principals =
            ComposePrincipals(catalog, scenario, source, diagnostics);
        MaterialInventoryCompatibilityMap materials = ComposeStationMaterials(catalog, scenario, diagnostics);
        Dictionary<QualifiedContentKey, ShipDesign> designs =
            ComposeShipDesigns(catalog, scenario, materials, diagnostics);
        SensorDeployableDefinition[] deployables = ComposeSensorDeployables(catalog,
            SelectedDefinitionKeys(scenario, SensorDeployableKind), diagnostics);
        CargoDispositionPolicy? cargoPolicy = ComposeCargoPolicy(catalog, scenario, diagnostics);
        if (!TryDefinitionReference(
                scenario.Values,
                "playerPrincipal",
                PrincipalKind,
                principals.Keys,
                source,
                "$scenario.values.playerPrincipal",
                diagnostics,
                out QualifiedContentKey? playerKey)
            || !TryDefinitionReference(
                scenario.Values,
                "standingPolicy",
                StandingPolicyKind,
                scenario.References,
                source,
                "$scenario.values.standingPolicy",
                diagnostics,
                out QualifiedContentKey? policyKey)
            || diagnostics.Count > 0)
        {
            return null;
        }

        StandingPolicy? standingPolicy = ComposeStandingPolicy(
            catalog,
            policyKey!,
            diagnostics);
        Dictionary<string, StarSystem> systems = ComposeSystems(
            scenario.Values,
            source,
            diagnostics);
        galaxyLayout = ComposeGalaxyLayout(
            scenario.Values,
            source,
            systems.ToDictionary(pair => pair.Key, pair => pair.Value.Id, StringComparer.Ordinal),
            diagnostics);
        ConnectorTopology? connectorTopology = declaresConnectorTopology
            ? ComposeConnectorTopology(scenario.Values, source, systems, diagnostics)
            : new ConnectorTopology([], []);
        List<InitialShipSetup> ships = ComposeShips(
            scenario.Values,
            source,
            systems,
            principals,
            designs,
            deployables.ToDictionary(definition => definition.Key),
            diagnostics);
        if (!TryString(scenario.Values, "playerCommandSource", source, "$scenario.values.playerCommandSource",
                diagnostics, out string? playerCommandSource)
            || standingPolicy is null || connectorTopology is null || diagnostics.Count > 0)
        {
            return null;
        }

        try
        {
            CommandSource playerSource = new(CommandSourceKind.Player, new CommandSourceId(playerCommandSource!));
            if (!TryComposeStationRuntime(catalog, scenario, materials, systems, designs, principals[playerKey!].Id,
                playerSource, navigation, diagnostics, out StationRuntimeSetup? stations, out GameSessionEconomySetup? economy)) return null;
            if (!TryComposeStartingStations(scenario, ships, principals, systems, stations, diagnostics,
                out stations, out InitialStationInventorySetup[] stationInventories)) return null;
            return new GameSessionSetup(
                systems.Values,
                ships,
                connectorTopology,
                [],
                economy,
                new RelationshipSetup(
                    principals.Values,
                    principals[playerKey!].Id,
                    standingPolicy,
                    []),
                randomRootSeed,
                factRetentionCapacity,
                playerSource,
                deployables,
                cargoPolicy: cargoPolicy, stations: stations, dialogueDefinitions: dialogueDefinitions,
                stationInventories: stationInventories)
            {
                // Capture the allocation results here because runtime IDs can outlive the scenario.
                AuthoredSaveContent = new AuthoredSaveContent(content,
                    new ReadOnlyDictionary<ConstructionDesignId, QualifiedContentKey>(
                        designs.ToDictionary(pair => pair.Value.Id, pair => pair.Key)),
                    new ReadOnlyDictionary<PrincipalId, QualifiedContentKey>(
                        principals.ToDictionary(pair => pair.Value.Id, pair => pair.Key)),
                    policyKey!,
                    new ReadOnlyDictionary<MaterialId, QualifiedContentKey>(
                        materials.Mappings.ToDictionary(pair => pair.Key, pair => pair.Value.Key)),
                    new ReadOnlyDictionary<string, SystemId>(
                        systems.ToDictionary(pair => pair.Key, pair => pair.Value.Id, StringComparer.Ordinal)))
                {
                    ScenarioIdentity = new StaticScenarioIdentity(scenario.PackageId, scenario.Id),
                },
            };
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            diagnostics.Add(Diagnostic(source, "$scenario.values", "The static scenario violates clean-session invariants."));
            return null;
        }
    }

    /// <summary>Resolves explicit portable sensor capabilities without inventing tuning or item stock.</summary>
    private static SensorDeployableDefinition[] ComposeSensorDeployables(
        ResolvedContentCatalog catalog, IEnumerable<QualifiedContentKey> keys, List<ContentDiagnostic> diagnostics)
    {
        var definitions = new List<SensorDeployableDefinition>();
        foreach (QualifiedContentKey key in keys.OrderBy(key => key.ToString(), StringComparer.Ordinal))
        {
            ContentDefinitionSource definition = catalog.Definitions[key];
            if (!TryObjectProperties(definition.Values,
                    ["capacityCost", "deploymentRangeMeters", "sensorRadiusMeters"], key.ToString(), "$definition.values", diagnostics)
                || !TryPositiveUInt64(definition.Values, "capacityCost", key.ToString(),
                    "$definition.values.capacityCost", diagnostics, out ulong capacity)
                || !TryUInt64(definition.Values, "deploymentRangeMeters", key.ToString(),
                    "$definition.values.deploymentRangeMeters", diagnostics, out ulong deploymentRange)
                || !TryUInt64(definition.Values, "sensorRadiusMeters", key.ToString(),
                    "$definition.values.sensorRadiusMeters", diagnostics, out ulong sensorRadius))
                continue;
            definitions.Add(new SensorDeployableDefinition(key, definition.InvariantFallback,
                new Quantity(capacity), deploymentRange, sensorRadius));
        }
        return definitions.ToArray();
    }

    /// <summary>
    /// Assigns principal IDs from qualified-key order so input document order
    /// and worker completion order cannot affect runtime identity.
    /// </summary>
    private static Dictionary<QualifiedContentKey, PrincipalDefinition> ComposePrincipals(
        ResolvedContentCatalog catalog,
        StaticScenarioSource scenario,
        string source,
        List<ContentDiagnostic> diagnostics)
    {
        var bindings = SelectedDefinitionKeys(scenario, PrincipalKind).Select((key, index) =>
            KeyValuePair.Create(new PrincipalId(checked((uint)index + 1)), key));
        Dictionary<QualifiedContentKey, PrincipalDefinition> principals = ComposePrincipals(catalog, bindings, diagnostics);

        if (principals.Count == 0)
        {
            diagnostics.Add(Diagnostic(source, "$scenario.references", "The static scenario must select at least one principal definition."));
        }

        return principals;
    }

    /// <summary>Admits selected principal bodies with the numeric identities supplied by the caller.</summary>
    private static Dictionary<QualifiedContentKey, PrincipalDefinition> ComposePrincipals(
        ResolvedContentCatalog catalog, IEnumerable<KeyValuePair<PrincipalId, QualifiedContentKey>> bindings,
        List<ContentDiagnostic> diagnostics)
    {
        var principals = new Dictionary<QualifiedContentKey, PrincipalDefinition>();
        foreach ((PrincipalId id, QualifiedContentKey key) in bindings.OrderBy(binding => binding.Key.Value))
        {
            ContentDefinitionSource definition = catalog.Definitions[key];
            if (TryObjectProperties(definition.Values, [], key.ToString(), "$definition.values", diagnostics))
                principals.Add(key, new PrincipalDefinition(id, new PrincipalContentId(key.LocalId.Value), definition.InvariantFallback));
        }
        return principals;
    }

    /// <summary>
    /// Assigns construction design IDs from qualified-key order and admits only
    /// explicit maneuver, recipe and optional ship policy vocabulary.
    /// </summary>
    private static Dictionary<QualifiedContentKey, ShipDesign> ComposeShipDesigns(
        ResolvedContentCatalog catalog,
        StaticScenarioSource scenario,
        MaterialInventoryCompatibilityMap materials,
        List<ContentDiagnostic> diagnostics) =>
        ComposeShipDesigns(catalog, SelectedDefinitionKeys(scenario, ShipDesignKind).Select((key, index) =>
            KeyValuePair.Create(new ConstructionDesignId(checked((uint)index + 1)), key)), materials, diagnostics);

    /// <summary>Resolves the recipe and capabilities using the exact supplied design and material identities.</summary>
    private static Dictionary<QualifiedContentKey, ShipDesign> ComposeShipDesigns(
        ResolvedContentCatalog catalog, IEnumerable<KeyValuePair<ConstructionDesignId, QualifiedContentKey>> bindings,
        MaterialInventoryCompatibilityMap materials, List<ContentDiagnostic> diagnostics)
    {
        var designs = new Dictionary<QualifiedContentKey, ShipDesign>();
        foreach ((ConstructionDesignId id, QualifiedContentKey key) in bindings.OrderBy(binding => binding.Key.Value))
        {
            ContentDefinitionSource definition = catalog.Definitions[key];
            if (!TryShipDesignProperties(
                    definition.Values,
                    key.ToString(),
                    diagnostics)
                || !TryPositiveUInt64(definition.Values, "cargoCapacity", key.ToString(), "$definition.values.cargoCapacity", diagnostics, out ulong capacity)
                || !TryPositiveUInt64(definition.Values, "requiredWork", key.ToString(), "$definition.values.requiredWork", diagnostics, out ulong work)
                || !TryUInt64(definition.Values, "sensorRadiusMeters", key.ToString(), "$definition.values.sensorRadiusMeters", diagnostics, out ulong sensorRadius)
                || !TryUInt64(definition.Values, "pickupRangeMeters", key.ToString(), "$definition.values.pickupRangeMeters", diagnostics, out ulong pickupRange)
                || !TryComposeManeuverCapability(
                    definition.Values,
                    key.ToString(),
                    diagnostics,
                    out ShipManeuverCapability? maneuverCapability))
            {
                continue;
            }

            int beforeOptional = diagnostics.Count;
            StationConstructionCapability? construction = ComposeStationConstructionCapability(
                definition.Values, "stationConstructionCapability", key.ToString(), diagnostics);
            KeyValuePair<MaterialId, Quantity>[] inputs = [];
            if (definition.Values.Properties.ContainsKey("inputs")
                && !TryComposeStationMaterialQuantities(definition.Values, "inputs", definition, materials,
                    "$definition.values.inputs", diagnostics, out inputs)) continue;
            if (definition.Values.Properties.TryGetValue("autonomousCargoCollection", out ContentValue? cargoCollection)
                && cargoCollection is not ContentBooleanValue)
                diagnostics.Add(Diagnostic(key.ToString(), "$definition.values.autonomousCargoCollection",
                    "Autonomous cargo collection must be an explicit boolean."));
            if (diagnostics.Count != beforeOptional) continue;

            designs.Add(
                key,
                new ShipDesign(
                    id,
                    definition.InvariantFallback,
                    new ConstructionRecipe(inputs, new Work(work)),
                    new Quantity(capacity),
                    maneuverCapability!,
                    sensorRadius,
                    pickupRange,
                    autonomousCargoCollection: cargoCollection is ContentBooleanValue { Value: true },
                    stationConstructionCapability: construction));
        }

        return designs;
    }

    /// <summary>
    /// Enforces the complete ship-design vocabulary while allowing only the
    /// explicitly optional deceleration, station-builder capability, material inputs,
    /// and autonomous cargo collection to be absent.
    /// </summary>
    private static bool TryShipDesignProperties(
        ContentObjectValue? value,
        string source,
        List<ContentDiagnostic> diagnostics)
    {
        string[] required =
        [
            "baseAccelerationMetersPerSecondSquared",
            "baseMassKilograms",
            "cargoCapacity",
            "cruiseSpeedMetersPerSecond",
            "maximumSubCruiseSpeedMetersPerSecond",
            "movingSpoolDurationMilliseconds",
            "requiredWork",
            "sensorRadiusMeters",
            "pickupRangeMeters",
            "turnRateDegreesPerSecond",
        ];
        string[] properties = [.. required];
        foreach (string optional in new[] { "customPassiveDecelerationMetersPerSecondSquared", "stationConstructionCapability", "inputs", "autonomousCargoCollection" })
            if (value?.Properties.ContainsKey(optional) == true) properties = [.. properties, optional];
        return TryObjectProperties(
            value,
            properties,
            source,
            "$definition.values",
            diagnostics);
    }

    /// <summary>
    /// Resolves one ship's authored maneuver fields without binary floating
    /// point and publishes no partial capability after a diagnostic.
    /// </summary>
    private static bool TryComposeManeuverCapability(
        ContentObjectValue values,
        string source,
        List<ContentDiagnostic> diagnostics,
        out ShipManeuverCapability? capability)
    {
        if (!TryPositiveUInt64(
                values,
                "baseMassKilograms",
                source,
                "$definition.values.baseMassKilograms",
                diagnostics,
                out ulong baseMassKilograms)
            || !TryPositiveUInt64(
                values,
                "movingSpoolDurationMilliseconds",
                source,
                "$definition.values.movingSpoolDurationMilliseconds",
                diagnostics,
                out ulong movingSpoolDurationMilliseconds)
            || !TryManeuverAcceleration(
                values,
                "baseAccelerationMetersPerSecondSquared",
                source,
                diagnostics,
                out ManeuverAcceleration baseAcceleration)
            || !TryManeuverSpeed(
                values,
                "maximumSubCruiseSpeedMetersPerSecond",
                source,
                diagnostics,
                out ManeuverSpeed maximumSubCruiseSpeed)
            || !TryManeuverSpeed(
                values,
                "cruiseSpeedMetersPerSecond",
                source,
                diagnostics,
                out ManeuverSpeed cruiseSpeed)
            || !TryManeuverTurnRate(
                values,
                "turnRateDegreesPerSecond",
                source,
                diagnostics,
                out ManeuverTurnRate turnRate))
        {
            capability = null;
            return false;
        }

        ManeuverAcceleration? customPassiveDeceleration = null;
        if (values.Properties.ContainsKey(
                "customPassiveDecelerationMetersPerSecondSquared"))
        {
            if (!TryManeuverAcceleration(
                    values,
                    "customPassiveDecelerationMetersPerSecondSquared",
                    source,
                    diagnostics,
                    out ManeuverAcceleration authoredCustomPassiveDeceleration))
            {
                capability = null;
                return false;
            }

            customPassiveDeceleration = authoredCustomPassiveDeceleration;
        }

        capability = new ShipManeuverCapability(
            baseMassKilograms,
            baseAcceleration,
            customPassiveDeceleration,
            maximumSubCruiseSpeed,
            cruiseSpeed,
            turnRate,
            new SimulationDuration(movingSpoolDurationMilliseconds));
        return true;
    }

    /// <summary>Builds the single selected standing policy from validated exact integers.</summary>
    private static StandingPolicy? ComposeStandingPolicy(
        ResolvedContentCatalog catalog,
        QualifiedContentKey key,
        List<ContentDiagnostic> diagnostics)
    {
        if (!catalog.Definitions.TryGetValue(key, out ContentDefinitionSource? definition)
            || !TryObjectProperties(
                definition?.Values,
                ["adversarialThreshold", "alliedThreshold", "favorableThreshold", "initial", "maximum", "minimum", "neutralThreshold"],
                key.ToString(),
                "$definition.values",
                diagnostics))
        {
            return null;
        }

        string[] names = ["minimum", "maximum", "initial", "adversarialThreshold", "neutralThreshold", "favorableThreshold", "alliedThreshold"];
        long[] values = new long[names.Length];
        for (int index = 0; index < names.Length; index++)
        {
            if (!TryInt64(definition!.Values, names[index], key.ToString(), $"$definition.values.{names[index]}", diagnostics, out values[index]))
            {
                return null;
            }
        }

        try
        {
            return new StandingPolicy(
                new StandingPolicyId(key.LocalId.Value),
                new StandingValue(values[0]),
                new StandingValue(values[1]),
                new StandingValue(values[2]),
                new StandingValue(values[3]),
                new StandingValue(values[4]),
                new StandingValue(values[5]),
                new StandingValue(values[6]));
        }
        catch (ArgumentException)
        {
            diagnostics.Add(Diagnostic(key.ToString(), "$definition.values", "The standing policy bounds and thresholds are invalid."));
            return null;
        }
    }

    /// <summary>Assigns system IDs from scenario-local string identity order.</summary>
    private static Dictionary<string, StarSystem> ComposeSystems(
        ContentObjectValue scenario,
        string source,
        List<ContentDiagnostic> diagnostics)
    {
        if (!TryArray(scenario, "systems", source, "$scenario.values.systems", diagnostics, out ContentArrayValue? array))
        {
            return [];
        }

        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < array!.Items.Count; index++)
        {
            string path = $"$scenario.values.systems[{index}]";
            if (array.Items[index] is not ContentObjectValue item
                || !TryObjectProperties(item, ["fallback", "id"], source, path, diagnostics)
                || !TryString(item, "id", source, $"{path}.id", diagnostics, out string? id)
                || !TryString(item, "fallback", source, $"{path}.fallback", diagnostics, out string? fallback))
            {
                continue;
            }

            if (!entries.TryAdd(id!, fallback!))
            {
                diagnostics.Add(Diagnostic(source, $"{path}.id", "System identities must be unique."));
            }
        }

        var systems = new Dictionary<string, StarSystem>(StringComparer.Ordinal);
        int runtimeId = 1;
        foreach ((string id, string fallback) in entries)
        {
            systems.Add(id, new StarSystem(new SystemId(checked((uint)runtimeId)), fallback));
            runtimeId++;
        }

        if (systems.Count == 0)
        {
            diagnostics.Add(Diagnostic(source, "$scenario.values.systems", "The static scenario must contain at least one system."));
        }

        return systems;
    }

    /// <summary>
    /// Validates the required one-to-one system layout while keeping authored
    /// presentation coordinates separate from clean-session authority.
    /// </summary>
    private static ReadOnlyCollection<StaticGalaxyLayoutEntry> ComposeGalaxyLayout(
        ContentObjectValue scenario,
        string source,
        IReadOnlyDictionary<string, SystemId> systems,
        List<ContentDiagnostic> diagnostics)
    {
        if (!TryArray(
                scenario,
                "galaxyLayout",
                source,
                "$scenario.values.galaxyLayout",
                diagnostics,
                out ContentArrayValue? array))
        {
            return Array.AsReadOnly(Array.Empty<StaticGalaxyLayoutEntry>());
        }

        var entries = new Dictionary<string, StaticGalaxyLayoutEntry>(StringComparer.Ordinal);
        for (int index = 0; index < array!.Items.Count; index++)
        {
            string path = $"$scenario.values.galaxyLayout[{index}]";
            if (array.Items[index] is not ContentObjectValue item
                || !TryObjectProperties(item, ["system", "x", "y"], source, path, diagnostics)
                || !TryString(item, "system", source, $"{path}.system", diagnostics, out string? systemId)
                || !TryDecimal(item, "x", source, $"{path}.x", diagnostics, out decimal x)
                || !TryDecimal(item, "y", source, $"{path}.y", diagnostics, out decimal y))
            {
                continue;
            }

            if (!systems.TryGetValue(systemId!, out SystemId system))
            {
                diagnostics.Add(Diagnostic(source, $"{path}.system", "The layout references an unknown scenario system."));
                continue;
            }

            if (!entries.TryAdd(systemId!, new StaticGalaxyLayoutEntry(system, x, y)))
            {
                diagnostics.Add(Diagnostic(source, $"{path}.system", "Each scenario system must have exactly one galaxy layout entry."));
            }
        }

        foreach (string systemId in systems.Keys.Order(StringComparer.Ordinal))
        {
            if (!entries.ContainsKey(systemId))
            {
                diagnostics.Add(Diagnostic(source, "$scenario.values.galaxyLayout", "Every scenario system must have one galaxy layout entry."));
            }
        }

        return Array.AsReadOnly(
            entries.Values.OrderBy(entry => entry.SystemId.Value).ToArray());
    }

    /// <summary>
    /// Composes optional authored connector topology into the existing
    /// simulation-owned topology model. Both arrays are required together so a
    /// scenario cannot silently expose endpoint positions without their
    /// declared traversal contract.
    /// </summary>
    private static ConnectorTopology? ComposeConnectorTopology(
        ContentObjectValue scenario,
        string source,
        IReadOnlyDictionary<string, StarSystem> systems,
        List<ContentDiagnostic> diagnostics)
    {
        Dictionary<string, ConnectorEndpoint> endpoints = ComposeConnectorEndpoints(
            scenario,
            source,
            systems,
            diagnostics);
        List<TransitConnection> connections = ComposeTransitConnections(
            scenario,
            source,
            endpoints,
            diagnostics);
        if (diagnostics.Count > 0)
        {
            return null;
        }

        try
        {
            return new ConnectorTopology(endpoints.Values, connections);
        }
        catch (ArgumentException)
        {
            diagnostics.Add(Diagnostic(
                source,
                "$scenario.values.transitConnections",
                "The connector topology contains an invalid endpoint or connection relationship."));
            return null;
        }
    }

    /// <summary>
    /// Assigns connector endpoint IDs from stable authored identity order and
    /// binds every endpoint to one declared system-local position.
    /// </summary>
    private static Dictionary<string, ConnectorEndpoint> ComposeConnectorEndpoints(
        ContentObjectValue scenario,
        string source,
        IReadOnlyDictionary<string, StarSystem> systems,
        List<ContentDiagnostic> diagnostics)
    {
        if (!TryArray(
                scenario,
                "connectorEndpoints",
                source,
                "$scenario.values.connectorEndpoints",
                diagnostics,
                out ContentArrayValue? array))
        {
            return new Dictionary<string, ConnectorEndpoint>(StringComparer.Ordinal);
        }

        var entries = new SortedDictionary<string, (ContentObjectValue Value, string Path)>(StringComparer.Ordinal);
        for (int index = 0; index < array!.Items.Count; index++)
        {
            string path = $"$scenario.values.connectorEndpoints[{index}]";
            if (array.Items[index] is not ContentObjectValue item
                || !TryObjectProperties(item, ["id", "system", "x", "y"], source, path, diagnostics)
                || !TryString(item, "id", source, $"{path}.id", diagnostics, out string? id))
            {
                continue;
            }

            if (!entries.TryAdd(id!, (item, path)))
            {
                diagnostics.Add(Diagnostic(source, $"{path}.id", "Connector endpoint identities must be unique."));
            }
        }

        var endpoints = new Dictionary<string, ConnectorEndpoint>(StringComparer.Ordinal);
        int runtimeId = 1;
        foreach ((string id, (ContentObjectValue item, string path)) in entries)
        {
            if (!TryString(item, "system", source, $"{path}.system", diagnostics, out string? systemId)
                || !systems.TryGetValue(systemId!, out StarSystem? system)
                || !TryInt64(item, "x", source, $"{path}.x", diagnostics, out long x)
                || !TryInt64(item, "y", source, $"{path}.y", diagnostics, out long y))
            {
                if (systemId is not null && !systems.ContainsKey(systemId))
                {
                    diagnostics.Add(Diagnostic(source, $"{path}.system", "The connector endpoint references an unknown scenario system."));
                }

                runtimeId++;
                continue;
            }

            endpoints.Add(
                id,
                new ConnectorEndpoint(
                    new ConnectorEndpointId(checked((uint)runtimeId)),
                    new SystemPosition(
                        system!.Id,
                        new SpatialPosition(new SpatialCoordinate(x), new SpatialCoordinate(y)))));
            runtimeId++;
        }

        return endpoints;
    }

    /// <summary>
    /// Assigns directed transit connection IDs from stable authored identity
    /// order and rejects unknown endpoints or non-positive durations before
    /// the authoritative topology is published.
    /// </summary>
    private static List<TransitConnection> ComposeTransitConnections(
        ContentObjectValue scenario,
        string source,
        Dictionary<string, ConnectorEndpoint> endpoints,
        List<ContentDiagnostic> diagnostics)
    {
        if (!TryArray(
                scenario,
                "transitConnections",
                source,
                "$scenario.values.transitConnections",
                diagnostics,
                out ContentArrayValue? array))
        {
            return [];
        }

        var entries = new SortedDictionary<string, (ContentObjectValue Value, string Path)>(StringComparer.Ordinal);
        for (int index = 0; index < array!.Items.Count; index++)
        {
            string path = $"$scenario.values.transitConnections[{index}]";
            if (array.Items[index] is not ContentObjectValue item
                || !TryObjectProperties(
                    item,
                    ["destinationEndpoint", "durationMilliseconds", "id", "sourceEndpoint"],
                    source,
                    path,
                    diagnostics)
                || !TryString(item, "id", source, $"{path}.id", diagnostics, out string? id))
            {
                continue;
            }

            if (!entries.TryAdd(id!, (item, path)))
            {
                diagnostics.Add(Diagnostic(source, $"{path}.id", "Transit connection identities must be unique."));
            }
        }

        List<TransitConnection> connections = [];
        int runtimeId = 1;
        foreach ((string _, (ContentObjectValue item, string path)) in entries)
        {
            if (!TryString(item, "sourceEndpoint", source, $"{path}.sourceEndpoint", diagnostics, out string? sourceId)
                || !TryString(item, "destinationEndpoint", source, $"{path}.destinationEndpoint", diagnostics, out string? destinationId)
                || !TryInt64(item, "durationMilliseconds", source, $"{path}.durationMilliseconds", diagnostics, out long durationMilliseconds))
            {
                runtimeId++;
                continue;
            }

            if (!endpoints.TryGetValue(sourceId!, out ConnectorEndpoint? sourceEndpoint))
            {
                diagnostics.Add(Diagnostic(source, $"{path}.sourceEndpoint", "The transit connection references an unknown connector endpoint."));
            }

            if (!endpoints.TryGetValue(destinationId!, out ConnectorEndpoint? destinationEndpoint))
            {
                diagnostics.Add(Diagnostic(source, $"{path}.destinationEndpoint", "The transit connection references an unknown connector endpoint."));
            }

            if (durationMilliseconds <= 0)
            {
                diagnostics.Add(Diagnostic(source, $"{path}.durationMilliseconds", "The transit duration must be positive."));
            }

            if (sourceEndpoint is null || destinationEndpoint is null || durationMilliseconds <= 0)
            {
                runtimeId++;
                continue;
            }

            connections.Add(
                new TransitConnection(
                    new TransitConnectionId(checked((uint)runtimeId)),
                    sourceEndpoint.Id,
                    destinationEndpoint.Id,
                    new SimulationDuration(checked((ulong)durationMilliseconds))));
            runtimeId++;
        }

        return connections;
    }

    /// <summary>Assigns ship, entity, and cargo IDs from scenario-local string identity order.</summary>
    private static List<InitialShipSetup> ComposeShips(
        ContentObjectValue scenario,
        string source,
        Dictionary<string, StarSystem> systems,
        IReadOnlyDictionary<QualifiedContentKey, PrincipalDefinition> principals,
        IReadOnlyDictionary<QualifiedContentKey, ShipDesign> designs,
        IReadOnlyDictionary<QualifiedContentKey, SensorDeployableDefinition> deployables,
        List<ContentDiagnostic> diagnostics)
    {
        if (!TryArray(scenario, "ships", source, "$scenario.values.ships", diagnostics, out ContentArrayValue? array))
        {
            return [];
        }

        var entries = new SortedDictionary<string, (ContentObjectValue Value, string Path)>(StringComparer.Ordinal);
        for (int index = 0; index < array!.Items.Count; index++)
        {
            string path = $"$scenario.values.ships[{index}]";
            string[] properties = array.Items[index] is ContentObjectValue candidate
                && candidate.Properties.ContainsKey("headingDegrees")
                ? ["controllerSource", "design", "headingDegrees", "id", "principal", "system", "x", "y"]
                : ["controllerSource", "design", "id", "principal", "system", "x", "y"];
            if (array.Items[index] is ContentObjectValue cargoCandidate && cargoCandidate.Properties.ContainsKey("cargo"))
                properties = [.. properties, "cargo"];
            if (array.Items[index] is not ContentObjectValue item
                || !TryObjectProperties(item, properties, source, path, diagnostics)
                || !TryString(item, "id", source, $"{path}.id", diagnostics, out string? id))
            {
                continue;
            }

            if (!entries.TryAdd(id!, (item, path)))
            {
                diagnostics.Add(Diagnostic(source, $"{path}.id", "Ship identities must be unique."));
            }
        }

        List<InitialShipSetup> ships = [];
        int runtimeId = 1;
        foreach ((string _, (ContentObjectValue item, string path)) in entries)
        {
            if (!TryString(item, "system", source, $"{path}.system", diagnostics, out string? systemId)
                || !systems.TryGetValue(systemId!, out StarSystem? system)
                || !TryString(item, "controllerSource", source, $"{path}.controllerSource", diagnostics, out string? controllerSource)
                || !TryInt64(item, "x", source, $"{path}.x", diagnostics, out long x)
                || !TryInt64(item, "y", source, $"{path}.y", diagnostics, out long y)
                || !TryReference(item, "principal", PrincipalKind, principals, source, $"{path}.principal", diagnostics, out PrincipalDefinition? principal)
                || !TryReference(item, "design", ShipDesignKind, designs, source, $"{path}.design", diagnostics, out ShipDesign? design))
            {
                if (systemId is not null && !systems.ContainsKey(systemId))
                {
                    diagnostics.Add(Diagnostic(source, $"{path}.system", "The ship references an unknown scenario system."));
                }

                runtimeId++;
                continue;
            }

            uint id = checked((uint)runtimeId);
            ShipHeading heading = ShipHeading.Zero;
            if (item.Properties.ContainsKey("headingDegrees")
                && !TryShipHeading(
                    item,
                    "headingDegrees",
                    source,
                    $"{path}.headingDegrees",
                    diagnostics,
                    out heading))
            {
                runtimeId++;
                continue;
            }

            ships.Add(
                new InitialShipSetup(
                    new EntityId(id),
                    new ShipId(id),
                    new InventoryId(id),
                    principal!.Id,
                    design!,
                    new SystemPosition(
                        system!.Id,
                        new SpatialPosition(new SpatialCoordinate(x), new SpatialCoordinate(y))),
                    new ActorController(ActorControllerKind.Player, new CommandSourceId(controllerSource!)),
                    heading,
                    ComposeInitialCargo(item, deployables, design!.CargoCapacity, source, path, diagnostics)));
            runtimeId++;
        }

        if (ships.Count == 0)
        {
            diagnostics.Add(Diagnostic(source, "$scenario.values.ships", "The approved minimal scenario must contain at least one player-controlled ship."));
        }

        return ships;
    }

    /// <summary>Resolves one definition per discrete item; no count expansion or implicit stock is admitted.</summary>
    private static List<PhysicalDefinition> ComposeInitialCargo(ContentObjectValue ship,
        IReadOnlyDictionary<QualifiedContentKey, SensorDeployableDefinition> definitions,
        Quantity capacity, string source, string path, List<ContentDiagnostic> diagnostics)
    {
        if (!ship.Properties.ContainsKey("cargo")) return [];
        if (!TryArray(ship, "cargo", source, $"{path}.cargo", diagnostics, out ContentArrayValue? cargo)) return [];
        var result = new List<PhysicalDefinition>();
        Quantity used = Quantity.Zero;
        for (int index = 0; index < cargo!.Items.Count; index++)
        {
            if (cargo.Items[index] is ContentStringValue text)
            {
                try
                {
                    QualifiedContentKey key = QualifiedContentKey.Parse(text.Value);
                    if (definitions.TryGetValue(key, out SensorDeployableDefinition? definition))
                    {
                        if (definition.Physical.CapacityCost > capacity.Subtract(used))
                        {
                            diagnostics.Add(Diagnostic(source, $"{path}.cargo[{index}]", "Initial cargo exceeds the ship's capacity."));
                            continue;
                        }
                        result.Add(definition.Physical);
                        used = used.Add(definition.Physical.CapacityCost);
                        continue;
                    }
                }
                catch (ArgumentException) { /* Report the same stable diagnostic for malformed and unavailable keys. */ }
            }
            diagnostics.Add(Diagnostic(source, $"{path}.cargo[{index}]", "Cargo must name a selected sensor-deployable definition."));
        }
        return result;
    }

    /// <summary>Reads one optional exact scenario heading and canonicalizes 360 degrees.</summary>
    private static bool TryShipHeading(
        ContentObjectValue owner,
        string name,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out ShipHeading value)
    {
        if (TryString(owner, name, source, path, diagnostics, out string? authored))
        {
            try
            {
                value = ShipHeading.ParseDegrees(authored!);
                return true;
            }
            catch (FormatException)
            {
                diagnostics.Add(Diagnostic(
                    source,
                    path,
                    "The property must be an invariant decimal from 0 through 360 with at most three fractional digits."));
            }
        }

        value = default;
        return false;
    }

    /// <summary>Checks that an object has exactly the approved property set.</summary>
    private static bool TryObjectProperties(
        ContentObjectValue? value,
        IEnumerable<string> expected,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics)
    {
        if (value is null)
        {
            diagnostics.Add(Diagnostic(source, path, "The value must be an object."));
            return false;
        }

        string[] expectedNames = expected.Order(StringComparer.Ordinal).ToArray();
        string[] actualNames = value.Properties.Keys.Order(StringComparer.Ordinal).ToArray();
        if (actualNames.SequenceEqual(expectedNames, StringComparer.Ordinal))
        {
            return true;
        }

        diagnostics.Add(Diagnostic(source, path, "The object does not contain exactly the approved properties."));
        return false;
    }

    /// <summary>Reads one required authored array without accepting a scalar substitute.</summary>
    private static bool TryArray(
        ContentObjectValue owner,
        string name,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out ContentArrayValue? value)
    {
        if (owner.Properties.TryGetValue(name, out ContentValue? raw) && raw is ContentArrayValue array)
        {
            value = array;
            return true;
        }

        diagnostics.Add(Diagnostic(source, path, "The property must be an array."));
        value = null;
        return false;
    }

    /// <summary>Reads one required non-empty authored string.</summary>
    private static bool TryString(
        ContentObjectValue owner,
        string name,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out string? value)
    {
        if (owner.Properties.TryGetValue(name, out ContentValue? raw)
            && raw is ContentStringValue text
            && !string.IsNullOrWhiteSpace(text.Value))
        {
            value = text.Value;
            return true;
        }

        diagnostics.Add(Diagnostic(source, path, "The property must be a non-empty string."));
        value = null;
        return false;
    }

    /// <summary>Reads one positive exact fixed-point acceleration string.</summary>
    private static bool TryManeuverAcceleration(
        ContentObjectValue owner,
        string name,
        string source,
        List<ContentDiagnostic> diagnostics,
        out ManeuverAcceleration value)
    {
        if (TryString(
                owner,
                name,
                source,
                $"$definition.values.{name}",
                diagnostics,
                out string? authored))
        {
            try
            {
                value = ManeuverAcceleration.ParseMetersPerSecondSquared(authored!);
                return true;
            }
            catch (FormatException)
            {
                diagnostics.Add(Diagnostic(
                    source,
                    $"$definition.values.{name}",
                    "The property must be a positive invariant decimal with at most three fractional digits."));
            }
        }

        value = default;
        return false;
    }

    /// <summary>Reads one positive exact fixed-point speed string.</summary>
    private static bool TryManeuverSpeed(
        ContentObjectValue owner,
        string name,
        string source,
        List<ContentDiagnostic> diagnostics,
        out ManeuverSpeed value)
    {
        if (TryString(
                owner,
                name,
                source,
                $"$definition.values.{name}",
                diagnostics,
                out string? authored))
        {
            try
            {
                value = ManeuverSpeed.ParseMetersPerSecond(authored!);
                return true;
            }
            catch (FormatException)
            {
                diagnostics.Add(Diagnostic(
                    source,
                    $"$definition.values.{name}",
                    "The property must be a positive invariant decimal with at most three fractional digits."));
            }
        }

        value = default;
        return false;
    }

    /// <summary>Reads one positive exact fixed-point turn-rate string.</summary>
    private static bool TryManeuverTurnRate(
        ContentObjectValue owner,
        string name,
        string source,
        List<ContentDiagnostic> diagnostics,
        out ManeuverTurnRate value)
    {
        if (TryString(
                owner,
                name,
                source,
                $"$definition.values.{name}",
                diagnostics,
                out string? authored))
        {
            try
            {
                value = ManeuverTurnRate.ParseDegreesPerSecond(authored!);
                return true;
            }
            catch (FormatException)
            {
                diagnostics.Add(Diagnostic(
                    source,
                    $"$definition.values.{name}",
                    "The property must be a positive invariant decimal with at most three fractional digits."));
            }
        }

        value = default;
        return false;
    }

    /// <summary>Reads one exact integral Int64 authored number.</summary>
    private static bool TryInt64(
        ContentObjectValue owner,
        string name,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out long value)
    {
        if (owner.Properties.TryGetValue(name, out ContentValue? raw)
            && raw is ContentNumberValue number
            && decimal.Truncate(number.Value) == number.Value
            && number.Value >= long.MinValue
            && number.Value <= long.MaxValue)
        {
            value = decimal.ToInt64(number.Value);
            return true;
        }

        diagnostics.Add(Diagnostic(source, path, "The property must be an exact signed 64-bit integer."));
        value = 0;
        return false;
    }

    /// <summary>Reads one authored decimal presentation coordinate.</summary>
    private static bool TryDecimal(
        ContentObjectValue owner,
        string name,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out decimal value)
    {
        if (owner.Properties.TryGetValue(name, out ContentValue? raw)
            && raw is ContentNumberValue number)
        {
            value = number.Value;
            return true;
        }

        diagnostics.Add(Diagnostic(source, path, "The property must be a finite decimal coordinate."));
        value = 0;
        return false;
    }

    /// <summary>Reads one exact integral UInt64 authored number.</summary>
    private static bool TryUInt64(
        ContentObjectValue owner,
        string name,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out ulong value)
    {
        if (owner.Properties.TryGetValue(name, out ContentValue? raw)
            && raw is ContentNumberValue number
            && decimal.Truncate(number.Value) == number.Value
            && number.Value >= 0
            && number.Value <= ulong.MaxValue)
        {
            value = decimal.ToUInt64(number.Value);
            return true;
        }

        diagnostics.Add(Diagnostic(source, path, "The property must be an exact unsigned 64-bit integer."));
        value = 0;
        return false;
    }

    /// <summary>Reads one exact positive UInt64 authored number.</summary>
    private static bool TryPositiveUInt64(
        ContentObjectValue owner,
        string name,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out ulong value)
    {
        if (!TryUInt64(owner, name, source, path, diagnostics, out value))
        {
            return false;
        }

        if (value > 0)
        {
            return true;
        }

        diagnostics.Add(Diagnostic(source, path, "The property must be positive."));
        return false;
    }

    /// <summary>Resolves one scenario property to a selected definition key.</summary>
    private static bool TryDefinitionReference(
        ContentObjectValue owner,
        string name,
        string expectedKind,
        IEnumerable<QualifiedContentKey> allowed,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out QualifiedContentKey? key)
    {
        if (!TryString(owner, name, source, path, diagnostics, out string? raw))
        {
            key = null;
            return false;
        }

        try
        {
            key = QualifiedContentKey.Parse(raw!);
        }
        catch (ArgumentException)
        {
            diagnostics.Add(Diagnostic(source, path, "The property must be a qualified content key."));
            key = null;
            return false;
        }

        if (key.ContentKind.Value == expectedKind && allowed.Contains(key))
        {
            return true;
        }

        diagnostics.Add(Diagnostic(source, path, "The definition reference has the wrong kind or is not selected by the scenario."));
        key = null;
        return false;
    }

    /// <summary>Resolves one object property through a typed composed-definition map.</summary>
    private static bool TryReference<T>(
        ContentObjectValue owner,
        string name,
        string expectedKind,
        IReadOnlyDictionary<QualifiedContentKey, T> values,
        string source,
        string path,
        List<ContentDiagnostic> diagnostics,
        out T? value)
        where T : class
    {
        if (TryDefinitionReference(owner, name, expectedKind, values.Keys, source, path, diagnostics, out QualifiedContentKey? key)
            && values.TryGetValue(key!, out T? resolved))
        {
            value = resolved;
            return true;
        }

        value = null;
        return false;
    }

    private static ContentDiagnostic Diagnostic(string source, string path, string message) =>
        new(ContentDiagnosticKind.InvalidValue, source, path, message);
}
