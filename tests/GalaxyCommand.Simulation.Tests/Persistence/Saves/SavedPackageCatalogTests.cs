using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

public sealed class SavedPackageCatalogTests
{
    [Fact]
    public void ResolvesOnlyRecordedPackageIds()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("galaxy-saved-packages-");
        try
        {
            PackageId recorded = PackageId.Create("recorded");
            PackageId added = PackageId.Create("added");
            File.WriteAllText(Path.Combine(root.FullName, "package.json"),
                """{"format":"galaxy-command-content-package","schemaVersion":1,"packageId":"recorded","dependencies":[],"documents":[]}""");
            var registered = new Dictionary<PackageId, string>
            {
                [recorded] = root.FullName,
                [added] = Path.Combine(root.FullName, "unavailable"),
            };

            CheckpointResult<ResolvedContentSet> result = SavedPackageCatalog.Resolve([recorded], registered, Options());

            Assert.True(result.IsSuccess, result.Failure?.Message);
            Assert.Equal(recorded, Assert.Single(result.Value!.Packages).Key);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReportsTheFirstMissingRegistrationByPackageId()
    {
        CheckpointResult<ResolvedContentSet> result = SavedPackageCatalog.Resolve(
            [PackageId.Create("second"), PackageId.Create("first")], new Dictionary<PackageId, string>(), Options());

        Assert.Equal(CheckpointFailureKind.IncompatibleContent, result.Failure!.Kind);
        Assert.Equal("$.compatibility.content.packages", result.Failure.Path);
        Assert.Contains("'first'", result.Failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CatalogNormalizationLimitReturnsTypedContentFailure()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("galaxy-saved-packages-");
        try
        {
            PackageId recorded = PackageId.Create("recorded");
            File.WriteAllText(Path.Combine(root.FullName, "package.json"),
                """{"format":"galaxy-command-content-package","schemaVersion":1,"packageId":"recorded","dependencies":[],"documents":[{"path":"a.json","kind":"definitions"},{"path":"b.json","kind":"definitions"}]}""");
            foreach (string id in new[] { "a", "b" })
            {
                string fallback = new('x', 140);
                string definition = $$$"""{"format":"galaxy-command-content-definitions","schemaVersion":5,"definitions":[{"kind":"material","id":"{{{id}}}","fallback":"{{{fallback}}}","references":[],"values":{}}]}""";
                File.WriteAllText(Path.Combine(root.FullName, id + ".json"), definition);
            }
            var options = new ContentValidationOptions(new ContentJsonLimits(340, 10, 200, 10, 10, 10, 10),
                new ContentKindRegistry([ContentKind.Create("material")]), 1);

            CheckpointResult<ResolvedContentSet> result = SavedPackageCatalog.Resolve([recorded],
                new Dictionary<PackageId, string> { [recorded] = root.FullName }, options);

            Assert.Equal(CheckpointFailureKind.IncompatibleContent, result.Failure!.Kind);
            Assert.Contains("limit", result.Failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static ContentValidationOptions Options() =>
        new(ContentJsonLimits.ProductionDefaults, new ContentKindRegistry([]), 2);
}
