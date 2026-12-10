using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>Describes the corrective action available for a failed saved-content load.</summary>
public enum SaveContentFailureKind
{
    Missing,
    Incompatible,
    Invalid,
    Unknown,
}

/// <summary>Contains safe structured context both the player and local diagnostics may use.</summary>
public sealed record SaveContentFailure(
    SaveContentFailureKind Kind,
    PackageId? PackageId,
    string Code,
    PackageVersion? RequiredVersion = null,
    PackageVersion? AvailableVersion = null,
    QualifiedContentKey? DefinitionKey = null,
    string? Document = null,
    string? FieldPath = null)
{
    /// <summary>Attributes a failure to a definition or a canonical reference in the resolved catalog.</summary>
    internal static SaveContentFailure ForDefinition(
        SaveContentFailureKind kind, QualifiedContentKey key, string code, ResolvedContentSet catalog, string? fieldPath = null)
    {
        ResolvedContentPackage? package = catalog.Packages.GetValueOrDefault(key.PackageId);
        string? document = null;
        if (package is not null && catalog.DefinitionSources.TryGetValue(key, out ContentSourceLocation? source))
            document = Path.GetRelativePath(Path.GetDirectoryName(package.ManifestPath)!, source.DocumentPath);

        return new(kind, package?.Manifest.PackageId, code, AvailableVersion: package?.Manifest.Version,
            DefinitionKey: package is null ? null : key, Document: SafeDocument(document), FieldPath: SafeFieldPath(fieldPath));
    }

    /// <summary>Omits paths that could disclose arbitrary document keys or machine locations.</summary>
    internal static string? SafeFieldPath(string? path) =>
        path is { Length: > 0 and <= 1024 } && path[0] == '$'
        && path.All(character => char.IsAsciiLetterOrDigit(character) || character is '$' or '.' or '_' or '-' or '[' or ']')
            ? path : null;

    /// <summary>Omits paths whose keys came from untrusted JSON rather than an approved schema.</summary>
    internal static string? SafeFieldPath(ContentDiagnostic diagnostic)
    {
        if (diagnostic.Kind is ContentDiagnosticKind.UnknownProperty or ContentDiagnosticKind.DuplicateProperty
            or ContentDiagnosticKind.LimitExceeded) return null;

        // Neutral content values can contain arbitrary property names. The
        // package loader knows the envelope's field, but not the value schema.
        const string values = ".values.";
        int valuesStart = diagnostic.Path.IndexOf(values, StringComparison.Ordinal);
        return SafeFieldPath(valuesStart < 0 ? diagnostic.Path : diagnostic.Path[..(valuesStart + values.Length - 1)]);
    }

    /// <summary>Exposes only simple, package-relative document names from validated provenance.</summary>
    internal static string? SafeDocument(string? document)
    {
        if (document is not { Length: > 0 and <= 1024 }) return null;
        string normalized = document.Replace(Path.DirectorySeparatorChar, '/');
        return !Path.IsPathRooted(document)
            && normalized.All(character => char.IsAsciiLetterOrDigit(character) || character is '/' or '_' or '-' or '.' or ' ')
            && normalized.Split('/').All(segment => segment is not ("" or "." or ".."))
            ? normalized : null;
    }
}
