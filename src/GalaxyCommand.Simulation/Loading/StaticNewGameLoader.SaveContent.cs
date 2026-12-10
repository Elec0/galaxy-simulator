using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>Provides resolved definition bodies to the checkpoint codec without creating session owners.</summary>
internal sealed record ResolvedSavedDefinitions(
    MaterialInventoryCompatibilityMap Materials,
    PhysicalDefinitionCatalog Physical,
    IReadOnlyList<ShipDesign> Ships,
    IReadOnlyList<PrincipalDefinition> Principals,
    StandingPolicy StandingPolicy,
    IReadOnlyList<SensorDeployableDefinition> Sensors,
    StationDefinitionCatalog Stations,
    CargoDispositionPolicy? CargoPolicy,
    StationStorageLossPolicy? StationLossPolicy,
    DialogueDefinitionCatalog Dialogue);

public static partial class StaticNewGameLoader
{
    /// <summary>Reuses the authored definition adapters with the saved bindings, independent of scenario setup.</summary>
    internal static CheckpointResult<ResolvedSavedDefinitions> ResolveSavedDefinitions(
        ResolvedContentSet content, SavedDefinitionSelection selection)
    {
        const string source = "saved-content";
        const string path = "$.compatibility.content.definitions";
        ResolvedContentCatalog catalog = content.Catalog;
        (string Kind, IEnumerable<QualifiedContentKey> Keys)[] definitions =
        [
            (ShipDesignKind, selection.Ships.Values),
            (PrincipalKind, selection.Principals.Values),
            (StandingPolicyKind, [selection.StandingPolicy]),
            ("material", selection.Materials.Values),
            (SensorDeployableKind, selection.Sensors),
            ("station", selection.StationBases),
            ("station-module", selection.StationModules),
            ("dialogue", selection.Dialogue),
            (CargoPolicyKind, selection.CargoPolicy is { } cargoKey ? [cargoKey] : []),
            ("station-storage-loss-policy", selection.StationLossPolicy is { } lossKey ? [lossKey] : []),
        ];
        foreach ((string kind, IEnumerable<QualifiedContentKey> keys) in definitions)
        {
            var seen = new HashSet<QualifiedContentKey>();
            foreach (QualifiedContentKey key in keys.OrderBy(key => key?.ToString(), StringComparer.Ordinal))
                if (key is null || key.ContentKind.Value != kind || !catalog.Definitions.ContainsKey(key) || !seen.Add(key))
                    return SavedDefinitionsRejected(path, $"Saved reference '{key}' requires a unique available {kind} definition.");
        }
        if (selection.Ships.Keys.Any(id => id.Value == 0)
            || selection.Principals.Count == 0 || selection.Principals.Keys.Any(id => id.Value == 0)
            || selection.Materials.Keys.Any(id => id.Value == 0)
            || selection.Systems.Any(binding => string.IsNullOrWhiteSpace(binding.Key) || binding.Value.Value == 0)
            || selection.Systems.Values.Distinct().Count() != selection.Systems.Count)
            return SavedDefinitionsRejected(path, "Saved definition identities must use unique nonzero bindings.");

        List<ContentDiagnostic> diagnostics = [];
        MaterialInventoryCompatibilityMap materials = ComposeStationMaterials(catalog, selection.Materials, diagnostics);
        Dictionary<QualifiedContentKey, ShipDesign> ships = ComposeShipDesigns(catalog, selection.Ships, materials, diagnostics);
        Dictionary<QualifiedContentKey, PrincipalDefinition> principals = ComposePrincipals(catalog, selection.Principals, diagnostics);
        StandingPolicy? standing = ComposeStandingPolicy(catalog, selection.StandingPolicy, diagnostics);
        SensorDeployableDefinition[] sensors = ComposeSensorDeployables(catalog, selection.Sensors, diagnostics);
        StationDefinitionCatalog? stations = ComposeStationDefinitions(catalog, selection.StationBases, selection.StationModules,
            materials, selection.Systems, ships, source, path, diagnostics);
        CargoDispositionPolicy? cargo = selection.CargoPolicy is { } requestedCargo
            ? ComposeCargoPolicy(catalog.Definitions[requestedCargo], diagnostics) : null;
        StationStorageLossPolicy? loss = selection.StationLossPolicy is { } requestedLoss
            ? ComposeStationLossPolicy(catalog.Definitions[requestedLoss], diagnostics) : null;
        // The selected package catalog still supplies dialogue that can be started after load.
        DialogueContentLoadResult dialogue = DialogueContentLoader.Load(catalog);
        diagnostics.AddRange(dialogue.Diagnostics);

        if (diagnostics.Count > 0)
        {
            ContentDiagnostic first = diagnostics[0];
            // Definition adapters supply a stable source key. Only a key in
            // the accepted catalog can identify a package in the failure.
            QualifiedContentKey? key = catalog.Definitions.Keys.FirstOrDefault(candidate => candidate.ToString() == first.Source);
            SaveContentFailure? detail = key is null ? null : SaveContentFailure.ForDefinition(
                SaveContentFailureKind.Invalid, key, ContentDiagnosticCodes.GetCode(first.Kind), content,
                SaveContentFailure.SafeFieldPath(first));
            return SavedDefinitionsRejected(path, $"{first.Source} {first.Path}. {first.Message}", detail);
        }
        return CheckpointResult<ResolvedSavedDefinitions>.Success(new(materials,
            new PhysicalDefinitionCatalog(materials.Mappings.Values.Concat(sensors.Select(sensor => sensor.Physical))),
            Array.AsReadOnly(ships.Values.ToArray()), Array.AsReadOnly(principals.Values.ToArray()),
            standing!, Array.AsReadOnly(sensors), stations!, cargo, loss, dialogue.Catalog!));
    }

    private static CheckpointResult<ResolvedSavedDefinitions> SavedDefinitionsRejected(string path, string message,
        SaveContentFailure? detail = null) =>
        CheckpointResult<ResolvedSavedDefinitions>.Rejected(new(path, message, CheckpointFailureKind.IncompatibleContent) { Content = detail });
}
