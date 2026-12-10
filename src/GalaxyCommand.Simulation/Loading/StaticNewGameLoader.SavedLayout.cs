using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

public static partial class StaticNewGameLoader
{
    /// <summary>Validates authored map coordinates against the restored system bindings without composing a new game.</summary>
    internal static CheckpointResult<IReadOnlyList<StaticGalaxyLayoutEntry>> RecoverSavedGalaxyLayout(
        StaticScenarioIdentity identity, AuthoredSaveContent savedContent, PackageVersion? recordedVersion)
    {
        const string path = "$.scenario";
        ResolvedContentPackage? package = savedContent.Catalog.Packages.GetValueOrDefault(identity.PackageId);
        CheckpointResult<IReadOnlyList<StaticGalaxyLayoutEntry>> Reject(string message, SaveContentFailureKind kind,
            string code, string? fieldPath = null) =>
            CheckpointResult<IReadOnlyList<StaticGalaxyLayoutEntry>>.Rejected(new(path, message,
                CheckpointFailureKind.IncompatibleContent)
            {
                Content = new(kind, package?.Manifest.PackageId, code, package is null ? null : recordedVersion,
                    package?.Manifest.Version, FieldPath: SaveContentFailure.SafeFieldPath(fieldPath)),
            });

        StaticScenarioSource? scenario = ContentPipeline.FindScenarioForPresentation(savedContent.Catalog,
            identity.PackageId, identity.ScenarioId, ContentJsonLimits.ProductionDefaults);
        if (scenario is null)
            return Reject("The recorded static scenario is unavailable or ambiguous.", SaveContentFailureKind.Unknown,
                "scenario-unavailable");

        string source = $"{identity.PackageId}/scenario/{identity.ScenarioId}";
        List<ContentDiagnostic> diagnostics = [];
        Dictionary<string, StarSystem> systems = ComposeSystems(scenario.Values, source, diagnostics);
        if (diagnostics.Count > 0)
            return Reject("The recorded scenario's system definitions are invalid.", SaveContentFailureKind.Invalid,
                ContentDiagnosticCodes.GetCode(diagnostics[0].Kind), diagnostics[0].Path);
        if (systems.Count != savedContent.Systems.Count || !systems.Keys.All(savedContent.Systems.ContainsKey))
            return Reject("The recorded scenario's systems do not match the saved system bindings.",
                SaveContentFailureKind.Incompatible, "scenario-system-mismatch", "$scenario.values.systems");

        IReadOnlyList<StaticGalaxyLayoutEntry> layout = ComposeGalaxyLayout(scenario.Values, source, savedContent.Systems, diagnostics);
        return diagnostics.Count == 0
            ? CheckpointResult<IReadOnlyList<StaticGalaxyLayoutEntry>>.Success(layout)
            : Reject("The recorded scenario's galaxy layout is invalid.", SaveContentFailureKind.Invalid,
                ContentDiagnosticCodes.GetCode(diagnostics[0].Kind), diagnostics[0].Path);
    }
}
