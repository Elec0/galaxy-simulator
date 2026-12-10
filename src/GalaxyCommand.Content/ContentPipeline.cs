using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace GalaxyCommand.Content;

/// <summary>
/// Loads untrusted package directories through the production adapters and
/// publishes either one complete immutable content set or no content.
/// </summary>
public static class ContentPipeline
{
    /// <summary>
    /// Validates explicitly selected package directories. Read-only package
    /// loading may run concurrently, while reduction and publication use stable
    /// package and content-key order.
    /// </summary>
    public static ContentValidationResult Validate(
        IEnumerable<string> packageDirectories,
        ContentValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(packageDirectories);
        return ValidatePackages(packageDirectories.Select(directory => new PackageSelection(directory, null)), options);
    }

    /// <summary>
    /// Resolves the definition catalog for a recorded package set. Each manifest
    /// must claim its registered identity. Scenario documents are only new-game
    /// inputs, so this path only reads the manifest and definition documents.
    /// </summary>
    public static ContentValidationResult ValidateSelected(
        IReadOnlyDictionary<PackageId, string> packageDirectories,
        ContentValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(packageDirectories);
        return ValidatePackages(packageDirectories.Select(entry => new PackageSelection(entry.Value, entry.Key)), options);
    }

    /// <summary>
    /// Finds one readable scenario declaration in its already resolved package
    /// for presentation. A missing or ambiguous identity returns null. The
    /// result does not admit the scenario to new-game composition.
    /// </summary>
    public static StaticScenarioSource? FindScenarioForPresentation(
        ResolvedContentSet content, PackageId packageId, LocalContentId scenarioId, ContentJsonLimits limits)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(packageId);
        ArgumentNullException.ThrowIfNull(scenarioId);
        ArgumentNullException.ThrowIfNull(limits);
        if (!content.Packages.TryGetValue(packageId, out ResolvedContentPackage? package))
            return null;

        // A declaration stores a path, so match scenario identity only after decoding.
        string directory = Path.GetDirectoryName(package.ManifestPath)!;
        StaticScenarioSource? match = null;
        foreach (ContentDocumentDeclaration declaration in package.Manifest.Documents)
        {
            if (declaration.Kind != ContentDocumentKind.Scenario
                || !TryResolveDocumentPath(directory, declaration.Path, out string path))
                continue;

            ContentReadResult<StaticScenarioSource> read = ReadFile(path,
                bytes => ContentJsonAdapter.ReadScenario(bytes, packageId, limits, path));
            if (read.Value is not { } scenario || scenario.Id != scenarioId)
                continue;
            if (match is not null)
                return null;
            match = scenario;
        }

        return match;
    }

    /// <summary>Compiles one immutable catalog from independently read package inputs.</summary>
    private static ContentValidationResult ValidatePackages(
        IEnumerable<PackageSelection> packageDirectories,
        ContentValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        PackageSelection[] directories = packageDirectories.ToArray();
        if (directories.Length > options.Limits.MaximumContainerEntries)
        {
            return Rejected(
                options,
                [Diagnostic(ContentDiagnosticKind.LimitExceeded, "packages", "$", "The selected package count exceeds the production limit.")]);
        }

        ConcurrentBag<LoadedPackage> loaded = [];
        ConcurrentBag<ContentDiagnostic> diagnostics = [];
        Parallel.ForEach(
            directories,
            new ParallelOptions { MaxDegreeOfParallelism = options.MaximumDegreeOfParallelism },
            directory =>
            {
                PackageLoadResult result = LoadPackage(directory, options.Limits);
                foreach (ContentDiagnostic diagnostic in result.Diagnostics)
                {
                    diagnostics.Add(diagnostic);
                }

                if (result.Package is not null)
                {
                    loaded.Add(result.Package);
                }
            });

        List<LoadedPackage> packages = loaded.OrderBy(item => item.Source, StringComparer.Ordinal).ToList();
        List<ContentDiagnostic> failures = diagnostics.ToList();
        List<ContentDiagnostic> graphFailures = [];
        foreach (IGrouping<PackageId, LoadedPackage> collision in packages.GroupBy(item => item.Manifest.PackageId).Where(group => group.Count() > 1))
        {
            foreach (LoadedPackage package in collision)
            {
                graphFailures.Add(package.Locate(Diagnostic(ContentDiagnosticKind.IdentityCollision, package.Source, "$.packageId",
                    $"More than one selected manifest declares package '{collision.Key}'.")));
            }
        }

        Dictionary<PackageId, LoadedPackage> uniquePackages = packages
            .GroupBy(item => item.Manifest.PackageId)
            .ToDictionary(group => group.Key, group => group.First());
        foreach (LoadedPackage package in uniquePackages.Values)
        {
            foreach (PackageId dependency in package.Manifest.Dependencies)
            {
                if (!uniquePackages.ContainsKey(dependency))
                {
                    graphFailures.Add(package.Locate(Diagnostic(ContentDiagnosticKind.MissingDependency, package.Source, "$.dependencies",
                        "A declared package dependency is not selected.") with { MissingDependency = dependency }));
                }
            }
        }

        List<PackageId> packageOrder = ResolvePackageOrder(uniquePackages, graphFailures);
        failures.AddRange(graphFailures);
        var definitions = packages.SelectMany(package => package.Definitions).ToArray();
        var scenarios = packages.SelectMany(package => package.Scenarios).ToArray();
        foreach (var collision in definitions.GroupBy(item => item.Value.Key).Where(group => group.Count() > 1))
        {
            foreach (var definition in collision)
            {
                failures.Add(uniquePackages[definition.Value.Key.PackageId].Locate(Diagnostic(ContentDiagnosticKind.IdentityCollision,
                    definition.Source.DocumentPath, definition.Source.ModelPath, $"More than one definition declares '{collision.Key}'.")));
            }
        }

        foreach (var collision in scenarios.GroupBy(item => (item.Value.PackageId, item.Value.Id)).Where(group => group.Count() > 1))
        {
            foreach (var scenario in collision)
            {
                failures.Add(Diagnostic(ContentDiagnosticKind.IdentityCollision, scenario.Source.DocumentPath, "$.id",
                    $"More than one scenario declares '{collision.Key.PackageId}/scenario/{collision.Key.Id}'."));
            }
        }

        if (graphFailures.Count > 0)
        {
            return Rejected(options, failures);
        }

        HashSet<QualifiedContentKey> keys = definitions.Select(item => item.Value.Key).ToHashSet();
        foreach (var definition in definitions)
        {
            QualifiedContentKey key = definition.Value.Key;
            if (!options.ContentKinds.IsSupported(key.ContentKind))
            {
                failures.Add(uniquePackages[key.PackageId].Locate(Diagnostic(ContentDiagnosticKind.UnsupportedContentKind,
                    definition.Source.DocumentPath, definition.Source.ModelPath + ".kind", "The definition kind is not registered by trusted code.")));
            }

            ValidateReferences(definition.Value.References, keys, uniquePackages[key.PackageId],
                definition.Source, failures);
        }

        foreach (var scenario in scenarios)
        {
            ValidateReferences(scenario.Value.References, keys, uniquePackages[scenario.Value.PackageId],
                scenario.Source, failures);
        }

        if (failures.Count > 0)
        {
            return Rejected(options, failures);
        }

        ResolvedContentCatalog catalog = new(definitions.Select(item => item.Value));
        SortedDictionary<PackageId, string>? packageFingerprints = FingerprintPackages(packages, options.Limits, failures);
        if (packageFingerprints is null)
            return Rejected(options, failures);
        string catalogFingerprint = FingerprintCatalog(packageFingerprints);
        ResolvedContentSet content = new(
            packageOrder,
            catalog,
            scenarios.Select(item => item.Value).OrderBy(scenario => scenario.PackageId.Value, StringComparer.Ordinal)
                .ThenBy(scenario => scenario.Id.Value, StringComparer.Ordinal),
            catalogFingerprint,
            packageFingerprints,
            packages.Select(package => new ResolvedContentPackage(package.Manifest, package.Source)),
            definitions.Select(item => KeyValuePair.Create(item.Value.Key, item.Source)),
            scenarios.Select(item => KeyValuePair.Create((item.Value.PackageId, item.Value.Id), item.Source)));
        return new ContentValidationResult(content, []);
    }

    /// <summary>
    /// Loads a manifest and only its declared documents. No directory
    /// enumeration participates in authoritative content discovery.
    /// </summary>
    private static PackageLoadResult LoadPackage(PackageSelection selection, ContentJsonLimits limits)
    {
        string directory = selection.Directory;
        string fullDirectory;
        try
        {
            fullDirectory = Path.GetFullPath(directory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return PackageLoadResult.Failed(Diagnostic(ContentDiagnosticKind.StorageAccess, directory, "$", "The package directory path is invalid.") with
            {
                Package = selection.ExpectedId is { } registered ? new(registered, null, null) : null,
            });
        }

        string manifestPath = Path.Combine(fullDirectory, "package.json");
        ContentReadResult<ContentPackageSource> manifest = ReadFile(
            manifestPath,
            bytes => ContentJsonAdapter.ReadPackage(bytes, limits, manifestPath));
        if (!manifest.IsSuccess)
        {
            PackageId? registered = selection.ExpectedId;
            return PackageLoadResult.Failed(registered is null ? manifest.Diagnostics :
                manifest.Diagnostics.Select(diagnostic => diagnostic with { Package = new(registered, null, "package.json") }));
        }

        if (selection.ExpectedId is { } expectedId && manifest.Value!.PackageId != expectedId)
        {
            return PackageLoadResult.Failed(Diagnostic(ContentDiagnosticKind.InvalidValue, manifestPath, "$.packageId",
                $"The directory registered for package '{expectedId}' declares package '{manifest.Value.PackageId}'.") with
            {
                Package = new(expectedId, null, "package.json"),
                PackageIdentityMismatch = true,
            });
        }

        List<Sourced<ContentDefinitionSource>> definitions = [];
        List<Sourced<StaticScenarioSource>> scenarios = [];
        List<ContentDiagnostic> diagnostics = [];
        foreach (ContentDocumentDeclaration declaration in manifest.Value!.Documents)
        {
            if (selection.ExpectedId is not null && declaration.Kind == ContentDocumentKind.Scenario)
                continue;

            if (!TryResolveDocumentPath(fullDirectory, declaration.Path, out string documentPath))
            {
                diagnostics.Add(Diagnostic(ContentDiagnosticKind.InvalidValue, manifestPath, "$.documents", "A declared document path escapes its package directory."));
                continue;
            }

            if (declaration.Kind == ContentDocumentKind.Definitions)
            {
                ContentReadResult<ContentDefinitionsSource> result = ReadFile(
                    documentPath,
                    bytes => ContentJsonAdapter.ReadDefinitions(bytes, manifest.Value.PackageId, limits, documentPath));
                diagnostics.AddRange(result.Diagnostics);
                if (result.IsSuccess)
                {
                    definitions.AddRange(result.Value!.Definitions.Select((definition, index) =>
                        new Sourced<ContentDefinitionSource>(definition,
                            new ContentSourceLocation(documentPath, FormattableString.Invariant($"$.definitions[{index}]")))));
                }
            }
            else
            {
                ContentReadResult<StaticScenarioSource> result = ReadFile(
                    documentPath,
                    bytes => ContentJsonAdapter.ReadScenario(bytes, manifest.Value.PackageId, limits, documentPath));
                diagnostics.AddRange(result.Diagnostics);
                if (result.IsSuccess)
                {
                    scenarios.Add(new Sourced<StaticScenarioSource>(result.Value!, new ContentSourceLocation(documentPath, "$")));
                }
            }
        }

        var package = new LoadedPackage(manifestPath, manifest.Value, definitions, scenarios);
        return PackageLoadResult.Accepted(package, diagnostics.Select(package.Locate));
    }

    /// <summary>
    /// Reads one bounded file and maps storage failures to stable diagnostics
    /// without exposing exception text.
    /// </summary>
    private static ContentReadResult<T> ReadFile<T>(
        string path,
        Func<ReadOnlyMemory<byte>, ContentReadResult<T>> decode)
        where T : class
    {
        try
        {
            return decode(File.ReadAllBytes(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ContentReadResult<T>.Rejected(Diagnostic(ContentDiagnosticKind.StorageAccess, path, "$",
                "The declared content file could not be read.") with
            {
                FileMissing = exception is FileNotFoundException or DirectoryNotFoundException,
            });
        }
    }

    /// <summary>
    /// Resolves a declared path and keeps the full path below the package root;
    /// rooted paths and alternate separators cannot bypass this check.
    /// </summary>
    private static bool TryResolveDocumentPath(string directory, string declaration, out string path)
    {
        path = string.Empty;
        if (Path.IsPathRooted(declaration) || declaration.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        string root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.Combine(directory, declaration));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
        if (!candidate.StartsWith(root, StringComparison.Ordinal))
        {
            return false;
        }

        path = candidate;
        return true;
    }

    /// <summary>
    /// Produces a stable dependency-first order and reports a cycle without
    /// publishing a partial ordering.
    /// </summary>
    private static List<PackageId> ResolvePackageOrder(
        IReadOnlyDictionary<PackageId, LoadedPackage> packages,
        List<ContentDiagnostic> failures)
    {
        List<PackageId> order = [];
        HashSet<PackageId> visited = [];
        HashSet<PackageId> visiting = [];
        foreach (PackageId packageId in packages.Keys.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            if (!Visit(packageId, packages, visited, visiting, order))
            {
                failures.Add(Diagnostic(ContentDiagnosticKind.DependencyCycle, packageId.Value, "$.dependencies",
                    "The selected package dependency graph contains a cycle."));
                return [];
            }
        }

        return order;
    }

    /// <summary>Visits one package while maintaining the acyclic DFS stack invariant.</summary>
    private static bool Visit(
        PackageId packageId,
        IReadOnlyDictionary<PackageId, LoadedPackage> packages,
        ISet<PackageId> visited,
        ISet<PackageId> visiting,
        ICollection<PackageId> order)
    {
        if (visited.Contains(packageId))
        {
            return true;
        }

        if (!visiting.Add(packageId))
        {
            return false;
        }

        foreach (PackageId dependency in packages[packageId].Manifest.Dependencies.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            if (packages.ContainsKey(dependency) && !Visit(dependency, packages, visited, visiting, order))
            {
                return false;
            }
        }

        visiting.Remove(packageId);
        visited.Add(packageId);
        order.Add(packageId);
        return true;
    }

    /// <summary>Requires each reference to resolve within the package or a declared direct dependency.</summary>
    private static void ValidateReferences(
        IEnumerable<QualifiedContentKey> references,
        HashSet<QualifiedContentKey> keys,
        LoadedPackage package,
        ContentSourceLocation source,
        List<ContentDiagnostic> failures)
    {
        foreach (QualifiedContentKey reference in references)
        {
            if (!keys.Contains(reference))
            {
                failures.Add(package.Locate(Diagnostic(ContentDiagnosticKind.UnresolvedReference, source.DocumentPath,
                    source.ModelPath + ".references", $"Content reference '{reference}' does not resolve.")));
            }
            else if (reference.PackageId != package.Manifest.PackageId && !package.DirectDependencies.Contains(reference.PackageId))
            {
                failures.Add(package.Locate(Diagnostic(ContentDiagnosticKind.UndeclaredDependency, source.DocumentPath,
                    source.ModelPath + ".references", $"Content reference '{reference}' requires a direct dependency on '{reference.PackageId}'.")));
            }
        }
    }

    /// <summary>
    /// Fingerprints canonical package content rather than file bytes, document
    /// order, or input enumeration order.
    /// </summary>
    private static SortedDictionary<PackageId, string>? FingerprintPackages(
        IEnumerable<LoadedPackage> packages,
        ContentJsonLimits limits,
        List<ContentDiagnostic> failures)
    {
        SortedDictionary<PackageId, string> fingerprints = new(PackageIdComparer.Instance);
        foreach (LoadedPackage package in packages.OrderBy(item => item.Manifest.PackageId.Value, StringComparer.Ordinal))
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Append(hash, package.Manifest.PackageId.Value);
            foreach (PackageId dependency in package.Manifest.Dependencies.OrderBy(id => id.Value, StringComparer.Ordinal))
            {
                Append(hash, dependency.Value);
            }

            try
            {
                ContentDefinitionsSource definitions = new(
                    package.Definitions.Select(item => item.Value).OrderBy(item => item.Key, QualifiedContentKeyComparer.Instance));
                hash.AppendData(ContentJsonAdapter.WriteDefinitions(definitions, limits));
                foreach (StaticScenarioSource scenario in package.Scenarios.Select(item => item.Value).OrderBy(item => item.Id.Value, StringComparer.Ordinal))
                    hash.AppendData(ContentJsonAdapter.WriteScenario(scenario, limits));
            }
            catch (ContentDocumentEncodingLimitException)
            {
                // Canonical serialization can exceed the bound even when each original document fits.
                failures.Add(package.Locate(Diagnostic(ContentDiagnosticKind.LimitExceeded, package.Source, "$.documents",
                    $"Canonical content for package '{package.Manifest.PackageId}' exceeds the encoded document limit.")));
                return null;
            }

            fingerprints.Add(package.Manifest.PackageId, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
        }

        return fingerprints;
    }

    private static string FingerprintCatalog(IReadOnlyDictionary<PackageId, string> packageFingerprints)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach ((PackageId packageId, string fingerprint) in packageFingerprints.OrderBy(item => item.Key.Value, StringComparer.Ordinal))
        {
            Append(hash, packageId.Value);
            Append(hash, fingerprint);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void Append(IncrementalHash hash, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private static ContentValidationResult Rejected(
        ContentValidationOptions options,
        IEnumerable<ContentDiagnostic> diagnostics)
    {
        ContentDiagnostic[] stable = diagnostics
            .OrderBy(item => item.Source, StringComparer.Ordinal)
            .ThenBy(item => item.Path, StringComparer.Ordinal)
            .ThenBy(item => item.Kind)
            .ThenBy(item => item.Message, StringComparer.Ordinal)
            .Take(options.Limits.MaximumDiagnostics)
            .ToArray();
        return new ContentValidationResult(null, stable);
    }

    private static ContentDiagnostic Diagnostic(
        ContentDiagnosticKind kind,
        string source,
        string path,
        string message) => new(kind, source, path, message);

    private sealed record PackageSelection(string Directory, PackageId? ExpectedId);

    private sealed record LoadedPackage(
        string Source,
        ContentPackageSource Manifest,
        IReadOnlyList<Sourced<ContentDefinitionSource>> Definitions,
        IReadOnlyList<Sourced<StaticScenarioSource>> Scenarios)
    {
        internal HashSet<PackageId> DirectDependencies { get; } = Manifest.Dependencies.ToHashSet();

        /// <summary>Does not report a document outside the attributed package's trusted root.</summary>
        internal ContentDiagnostic Locate(ContentDiagnostic diagnostic)
        {
            string document = Path.GetRelativePath(Path.GetDirectoryName(Source)!, diagnostic.Source);
            bool inside = !Path.IsPathRooted(document) && document != ".."
                && !document.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            return diagnostic with
            {
                Package = new(Manifest.PackageId, Manifest.Version, inside ? document : null),
            };
        }
    }

    private sealed record Sourced<T>(T Value, ContentSourceLocation Source);

    private sealed record PackageLoadResult(LoadedPackage? Package, IReadOnlyList<ContentDiagnostic> Diagnostics)
    {
        internal static PackageLoadResult Accepted(
            LoadedPackage package,
            IEnumerable<ContentDiagnostic> diagnostics) => new(package, diagnostics.ToArray());

        internal static PackageLoadResult Failed(params ContentDiagnostic[] diagnostics) => new(null, diagnostics);

        internal static PackageLoadResult Failed(IEnumerable<ContentDiagnostic> diagnostics) => new(null, diagnostics.ToArray());
    }
}
