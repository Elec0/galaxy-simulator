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
                return Reject($"Saved package '{packageId}' is not registered.",
                    new(SaveContentFailureKind.Missing, packageId, "package-not-registered"));
            if (!selected.TryAdd(packageId, directory))
                return Reject($"Saved package '{packageId}' is listed more than once.");
        }

        ContentValidationResult validation = ContentPipeline.ValidateSelected(selected, options);
        if (validation.Content is { } catalog)
            return CheckpointResult<ResolvedContentSet>.Success(catalog);

        // Rejected dependencies can produce secondary graph errors. Attribute
        // a package read/validation failure before blaming a dependent package.
        ContentDiagnostic diagnostic = validation.Diagnostics.FirstOrDefault(item => item.MissingDependency is null)
            ?? validation.Diagnostics[0];
        // The checkpoint failure can be shown without disclosing local registration paths.
        return Reject($"{ContentDiagnosticCodes.GetCode(diagnostic.Kind)} {diagnostic.Message}", Describe(diagnostic, selected));
    }

    /// <summary>Distinguishes missing package roots from an incomplete or unreadable installed package.</summary>
    private static SaveContentFailure Describe(ContentDiagnostic diagnostic, Dictionary<PackageId, string> selected)
    {
        string code = ContentDiagnosticCodes.GetCode(diagnostic.Kind);
        if (diagnostic.MissingDependency is { } dependency && selected.ContainsKey(dependency))
            return new(SaveContentFailureKind.Missing, dependency, code);

        ContentPackageDiagnosticLocation? package = diagnostic.Package;
        SaveContentFailureKind kind = SaveContentFailureKind.Invalid;
        if (diagnostic.FileMissing && package?.Document == "package.json")
        {
            kind = SaveContentFailureKind.Missing;
            code = "package-manifest-missing";
        }
        else if (diagnostic.PackageIdentityMismatch)
        {
            kind = SaveContentFailureKind.Incompatible;
            code = "package-identity-mismatch";
        }
        else if (diagnostic.MissingDependency is not null)
        {
            // A retry must still load the exact recorded package set. Installing
            // a newly declared dependency cannot repair a changed manifest.
            kind = SaveContentFailureKind.Incompatible;
            code = "package-dependencies-mismatch";
        }

        return new(kind, package?.Id, code, AvailableVersion: package?.Version,
            Document: SaveContentFailure.SafeDocument(package?.Document), FieldPath: SaveContentFailure.SafeFieldPath(diagnostic));
    }

    private static CheckpointResult<ResolvedContentSet> Reject(string message, SaveContentFailure? detail = null) =>
        CheckpointResult<ResolvedContentSet>.Rejected(new(PackagesPath, message, CheckpointFailureKind.IncompatibleContent) { Content = detail });
}
