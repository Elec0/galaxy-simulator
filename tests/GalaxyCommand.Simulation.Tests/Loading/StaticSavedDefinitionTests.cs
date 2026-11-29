using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

public sealed class StaticSavedDefinitionTests
{
    [Fact]
    public void SavedDefinitionsRetainNumericBindingsWithoutScenarioSelection()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "GalaxyCommand.slnx")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        string package = Path.Combine(repository.FullName, "content", "built-in", "galaxy-command.core");
        ContentValidationResult validation = ContentPipeline.Validate([package],
            new(ContentJsonLimits.ProductionDefaults, StaticNewGameLoader.SupportedKinds, 1));
        Assert.True(validation.IsSuccess);

        var saved = new SavedDefinitionSelection(
            new Dictionary<ConstructionDesignId, QualifiedContentKey>
                { [new(19)] = QualifiedContentKey.Parse("galaxy-command.core/ship-design/starter-ship") },
            new Dictionary<PrincipalId, QualifiedContentKey>
                { [new(23)] = QualifiedContentKey.Parse("galaxy-command.core/principal/player") },
            QualifiedContentKey.Parse("galaxy-command.core/standing-policy/default-standing"),
            new Dictionary<MaterialId, QualifiedContentKey>(), new Dictionary<string, SystemId> { ["initial-system"] = new(31) },
            [], [], [], [], null, null);
        CheckpointResult<ResolvedSavedDefinitions> result = StaticNewGameLoader.ResolveSavedDefinitions(validation.Content!, saved);

        Assert.True(result.IsSuccess, result.Failure?.Message);
        Assert.Equal(new ConstructionDesignId(19), Assert.Single(result.Value!.Ships).Id);
        Assert.Equal(new PrincipalId(23), Assert.Single(result.Value.Principals).Id);
        Assert.Empty(result.Value.Stations.Stations);
    }
}
