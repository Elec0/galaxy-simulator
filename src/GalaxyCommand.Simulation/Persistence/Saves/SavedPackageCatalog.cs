using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>Resolves the save's package IDs through trusted host registrations.</summary>
internal static class SavedPackageCatalog
{
    private const string PackagesPath = "$.compatibility.content.packages";

    /// <summary>Loads only the recorded packages and rejects absent or mismatched registrations without publishing a partial catalog.</summary>
    internal static CheckpointResult<ResolvedContentSet> Resolve(
        IEnumerable<PackageId> packageIds,
        IReadOnlyDictionary<PackageId, string> registeredPackages,
        ContentValidationOptions options)
    {
        var selected = new Dictionary<PackageId, string>();
        foreach (PackageId packageId in packageIds.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            if (!registeredPackages.TryGetValue(packageId, out string? directory) || string.IsNullOrWhiteSpace(directory))
                return Reject($"Saved package '{packageId}' is not registered.");
            if (!selected.TryAdd(packageId, directory))
                return Reject($"Saved package '{packageId}' is listed more than once.");
        }

        ContentValidationResult validation = ContentPipeline.ValidateSelected(selected, options);
        if (validation.Content is { } catalog)
            return CheckpointResult<ResolvedContentSet>.Success(catalog);

        ContentDiagnostic diagnostic = validation.Diagnostics[0];
        // The checkpoint failure can be shown without disclosing local registration paths.
        return Reject($"{ContentDiagnosticCodes.GetCode(diagnostic.Kind)} {diagnostic.Message}");
    }

    private static CheckpointResult<ResolvedContentSet> Reject(string message) =>
        CheckpointResult<ResolvedContentSet>.Rejected(new(PackagesPath, message, CheckpointFailureKind.IncompatibleContent));
}
