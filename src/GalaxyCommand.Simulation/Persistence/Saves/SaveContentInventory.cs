using System.Text.Json;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>The selected package identities and gameplay fingerprints needed by one checkpoint.</summary>
internal sealed record SaveContentInventory
{
    private const string Path = "$.compatibility.content";
    private const string PackagesPath = Path + ".packages";
    private const string DefinitionsPath = Path + ".definitions";
    private readonly Package[] _packages;
    private readonly Definition[] _definitions;

    internal IReadOnlyList<PackageId> PackageIds => _packages.Select(package => package.Id).ToArray();

    internal PackageVersion? VersionOf(PackageId packageId) => _packages.FirstOrDefault(package => package.Id == packageId)?.Version;

    /// <summary>Adds the version recorded in the save without treating it as a compatibility gate.</summary>
    internal CheckpointValidationFailure WithRecordedVersion(CheckpointValidationFailure failure) =>
        failure.Content is { PackageId: { } packageId } detail
            ? failure with { Content = detail with { RequiredVersion = VersionOf(packageId) } }
            : failure;

    /// <summary>Checks recorded fingerprints before any domain definition or runtime owner is constructed.</summary>
    internal CheckpointValidationFailure? FindCatalogFailure(ResolvedContentSet catalog)
    {
        foreach (Definition definition in _definitions)
        {
            if (!catalog.GameplayFingerprints.TryGetValue(definition.Key, out string? fingerprint))
                return RejectDefinition(definition.Key, catalog, "definition-missing", $"Saved definition '{definition.Key}' is missing.");
            if (fingerprint != definition.Fingerprint)
                return RejectDefinition(definition.Key, catalog, "definition-fingerprint-mismatch",
                    $"Saved definition '{definition.Key}' has changed gameplay content.");
        }
        return null;
    }

    private CheckpointValidationFailure RejectDefinition(QualifiedContentKey key, ResolvedContentSet catalog, string code, string message) =>
        WithRecordedVersion(new(DefinitionsPath, message, CheckpointFailureKind.IncompatibleContent)
        {
            Content = SaveContentFailure.ForDefinition(SaveContentFailureKind.Incompatible, key, code, catalog),
        });

    private SaveContentInventory(IEnumerable<Package> packages, IEnumerable<Definition> definitions)
    {
        _packages = packages.OrderBy(package => package.Id.Value, StringComparer.Ordinal).ToArray();
        _definitions = definitions.OrderBy(definition => definition.Key.ToString(), StringComparer.Ordinal).ToArray();
    }

    /// <summary>Captures the selected package set and each reachable gameplay fingerprint once, including cycles.</summary>
    internal static SaveContentInventory Create(ResolvedContentSet catalog, IEnumerable<QualifiedContentKey> roots)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(roots);
        IEnumerable<Package> packages = catalog.Packages.Values.Select(package =>
            new Package(package.Manifest.PackageId, package.Manifest.Version));
        var seen = new HashSet<QualifiedContentKey>();
        var pending = new Stack<QualifiedContentKey>(roots);
        var definitions = new List<Definition>();
        while (pending.TryPop(out QualifiedContentKey? key))
        {
            if (!seen.Add(key)) continue;
            if (!catalog.Catalog.Definitions.TryGetValue(key, out ContentDefinitionSource? source) ||
                !catalog.GameplayFingerprints.TryGetValue(key, out string? fingerprint))
            {
                throw new CheckpointJsonException(DefinitionsPath, "A referenced definition is absent from the selected catalog.");
            }

            definitions.Add(new(key, fingerprint));
            foreach (QualifiedContentKey dependency in source.References)
            {
                pending.Push(dependency);
            }
        }

        return new(packages, definitions);
    }

    /// <summary>Writes the versioned inventory value in canonical package and definition order.</summary>
    internal void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteStartArray("packages");
        foreach (Package package in _packages)
        {
            writer.WriteStartObject();
            writer.WriteString("id", package.Id.Value);
            writer.WriteString("version", package.Version?.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("definitions");
        foreach (Definition definition in _definitions)
        {
            writer.WriteStartObject();
            writer.WriteString("key", definition.Key.ToString());
            writer.WriteString("fingerprint", definition.Fingerprint);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>Decodes the inventory after the save codec has applied its document bounds.</summary>
    internal static SaveContentInventory Read(JsonElement element)
    {
        CheckpointValueCodec.RequireMembers(element, ["packages", "definitions"], Path);
        Dictionary<PackageId, Package> packages = ReadPackages(element.GetProperty("packages"));
        List<Definition> definitions = ReadDefinitions(element.GetProperty("definitions"), packages);
        return new(packages.Values, definitions);
    }

    /// <summary>Requires the same selected package identities and reachable gameplay evidence, allowing metadata-only releases.</summary>
    internal void RequireCompatible(SaveContentInventory expected)
    {
        if (!_packages.Select(package => package.Id).SequenceEqual(expected._packages.Select(package => package.Id)))
            throw new CheckpointJsonException(PackagesPath, "Selected package identities differ from the saved inventory.");

        if (!_definitions.Select(definition => definition.Key).SequenceEqual(expected._definitions.Select(definition => definition.Key)))
            throw new CheckpointJsonException(DefinitionsPath, "Definition identities differ from the checkpoint's referenced content.");

        for (int i = 0; i < _definitions.Length; i++)
        {
            if (_definitions[i].Fingerprint != expected._definitions[i].Fingerprint)
                throw new CheckpointJsonException(DefinitionsPath, "A referenced definition has a different gameplay fingerprint.");
        }
    }

    /// <summary>Reads a package identity once, allowing null only for an undeclared release version.</summary>
    private static Dictionary<PackageId, Package> ReadPackages(JsonElement entries)
    {
        var packages = new Dictionary<PackageId, Package>();
        int index = 0;
        foreach (JsonElement value in RequireArray(entries, PackagesPath))
        {
            string path = FormattableString.Invariant($"{PackagesPath}[{index++}]");
            CheckpointValueCodec.RequireMembers(value, ["id", "version"], path);
            PackageId id = Parse(value.GetProperty("id"), path + ".id", PackageId.Create);
            JsonElement versionElement = value.GetProperty("version");
            PackageVersion? version = versionElement.ValueKind == JsonValueKind.Null
                ? null : Parse(versionElement, path + ".version", PackageVersion.Create);
            if (!packages.TryAdd(id, new(id, version)))
                throw new CheckpointJsonException(path + ".id", "A selected package identity is duplicated.");
        }

        return packages;
    }

    /// <summary>Requires unique qualified keys from the declared package set and canonical lowercase SHA-256 fingerprints.</summary>
    private static List<Definition> ReadDefinitions(JsonElement entries, IReadOnlyDictionary<PackageId, Package> packages)
    {
        var definitions = new List<Definition>();
        var keys = new HashSet<QualifiedContentKey>();
        foreach (JsonElement value in RequireArray(entries, DefinitionsPath))
        {
            string path = FormattableString.Invariant($"{DefinitionsPath}[{definitions.Count}]");
            CheckpointValueCodec.RequireMembers(value, ["key", "fingerprint"], path);
            QualifiedContentKey key = Parse(value.GetProperty("key"), path + ".key", QualifiedContentKey.Parse);
            if (!packages.ContainsKey(key.PackageId) || !keys.Add(key))
                throw new CheckpointJsonException(path + ".key", "A definition key is duplicated or belongs to an unselected package.");

            string fingerprint = RequireString(value.GetProperty("fingerprint"), path + ".fingerprint");
            if (fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigitLower))
                throw new CheckpointJsonException(path + ".fingerprint", "A lowercase SHA-256 fingerprint is required.");

            definitions.Add(new(key, fingerprint));
        }

        return definitions;
    }

    /// <summary>Reports invalid authored identities without echoing arbitrary save text.</summary>
    private static T Parse<T>(JsonElement value, string path, Func<string, T> parse)
    {
        string text = RequireString(value, path);
        try
        {
            return parse(text);
        }
        catch (ArgumentException)
        {
            throw new CheckpointJsonException(path, "An authored content identity or version is invalid.");
        }
    }

    private static JsonElement.ArrayEnumerator RequireArray(JsonElement value, string path) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray()
            : throw new CheckpointJsonException(path, "An array is required.");

    private static string RequireString(JsonElement value, string path) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()!
            : throw new CheckpointJsonException(path, "A string is required.");

    private sealed record Package(PackageId Id, PackageVersion? Version);
    private sealed record Definition(QualifiedContentKey Key, string Fingerprint);
}
