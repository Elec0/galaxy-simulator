using System.Text.Json;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

public sealed class SaveContentInventoryTests : IDisposable
{
    private static readonly QualifiedContentKey Scout = QualifiedContentKey.Parse("core/ship-design/scout");
    private static readonly QualifiedContentKey Alloy = QualifiedContentKey.Parse("supply/material/alloy");
    private static readonly QualifiedContentKey Ore = QualifiedContentKey.Parse("supply/material/ore");
    private static readonly QualifiedContentKey Spare = QualifiedContentKey.Parse("core/ship-design/spare");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"galaxy-inventory-{Guid.NewGuid():N}");

    [Fact]
    public void InventoryIncludesAllSelectedPackagesAndOnlyTheTransitiveDefinitions()
    {
        ResolvedContentSet catalog = Resolve("1.2.3", alloyDensity: 1);
        SaveContentInventory inventory = SaveContentInventory.Create(catalog, [Scout, Scout]);

        using JsonDocument document = Serialize(inventory);
        var packages = document.RootElement.GetProperty("packages").EnumerateArray().ToArray();
        Assert.Equal(["core", "cosmetic", "supply"], packages.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal("1.2.3", packages[0].GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Null, packages[1].GetProperty("version").ValueKind);
        var definitions = document.RootElement.GetProperty("definitions").EnumerateArray().ToArray();
        Assert.Equal([Scout.ToString(), Alloy.ToString(), Ore.ToString()],
            definitions.Select(item => item.GetProperty("key").GetString()));
        Assert.Equal(catalog.GameplayFingerprints[Alloy], definitions[1].GetProperty("fingerprint").GetString());
        SaveContentInventory.Read(document.RootElement).RequireCompatible(inventory);
    }

    [Fact]
    public void CompatibilityIgnoresReleaseVersionAndChecksTransitiveGameplayValues()
    {
        SaveContentInventory saved = SaveContentInventory.Create(Resolve("1.0.0", alloyDensity: 1), [Scout]);
        saved.RequireCompatible(SaveContentInventory.Create(Resolve("2.0.0", alloyDensity: 1), [Scout]));

        var failure = Assert.Throws<CheckpointJsonException>(() =>
            saved.RequireCompatible(SaveContentInventory.Create(Resolve("2.0.0", alloyDensity: 2), [Scout])));

        Assert.StartsWith("$.compatibility.content.definitions", failure.Path);
    }

    [Fact]
    public void UnknownReferencedDefinitionIsRejected()
    {
        ResolvedContentSet catalog = Resolve("1.0.0", alloyDensity: 1);
        var missing = QualifiedContentKey.Parse("core/ship-design/missing");

        var failure = Assert.Throws<CheckpointJsonException>(() => SaveContentInventory.Create(catalog, [missing]));

        Assert.Equal("$.compatibility.content.definitions", failure.Path);
    }

    [Fact]
    public void DuplicateSelectedPackageIsRejected()
    {
        using JsonDocument document = JsonDocument.Parse(
            """{"packages":[{"id":"core","version":null},{"id":"core","version":null}],"definitions":[]}""");

        var failure = Assert.Throws<CheckpointJsonException>(() => SaveContentInventory.Read(document.RootElement));

        Assert.Equal("$.compatibility.content.packages[1].id", failure.Path);
    }

    [Fact]
    public void InvalidGameplayFingerprintIsRejected()
    {
        using JsonDocument document = JsonDocument.Parse(
            """{"packages":[{"id":"core","version":null}],"definitions":[{"key":"core/ship-design/scout","fingerprint":"A"}]}""");

        var failure = Assert.Throws<CheckpointJsonException>(() => SaveContentInventory.Read(document.RootElement));

        Assert.Equal("$.compatibility.content.definitions[0].fingerprint", failure.Path);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private ResolvedContentSet Resolve(string releaseVersion, decimal alloyDensity)
    {
        string core = WritePackage("core", ["supply"], PackageVersion.Create(releaseVersion),
            new(Scout, "Scout", [Alloy], new ContentObjectValue([])),
            new(Spare, "Spare", [], new ContentObjectValue([])));
        string supply = WritePackage("supply", [], version: null,
            new(Alloy, "Alloy", [Ore], new ContentObjectValue([KeyValuePair.Create<string, ContentValue>("density", new ContentNumberValue(alloyDensity))])),
            new(Ore, "Ore", [], new ContentObjectValue([])));
        string cosmetic = WritePackage("cosmetic", [], version: null);
        var options = new ContentValidationOptions(ContentJsonLimits.ProductionDefaults,
            new ContentKindRegistry([ContentKind.Create("ship-design"), ContentKind.Create("material")]), 1);
        ContentValidationResult result = ContentPipeline.Validate([supply, core, cosmetic], options);
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics));
        return result.Content!;
    }

    private string WritePackage(string id, IEnumerable<string> dependencies, PackageVersion? version,
        params ContentDefinitionSource[] definitions)
    {
        string path = Path.Combine(_directory, id);
        Directory.CreateDirectory(path);
        var manifest = new ContentPackageSource(PackageId.Create(id), dependencies.Select(PackageId.Create),
            [new("definitions.json", ContentDocumentKind.Definitions)], version);
        File.WriteAllBytes(Path.Combine(path, "package.json"), ContentJsonAdapter.WritePackage(manifest, ContentJsonLimits.ProductionDefaults));
        File.WriteAllBytes(Path.Combine(path, "definitions.json"),
            ContentJsonAdapter.WriteDefinitions(new(definitions), ContentJsonLimits.ProductionDefaults));
        return path;
    }

    private static JsonDocument Serialize(SaveContentInventory inventory)
    {
        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes)) inventory.Write(writer);
        return JsonDocument.Parse(bytes.ToArray());
    }
}
