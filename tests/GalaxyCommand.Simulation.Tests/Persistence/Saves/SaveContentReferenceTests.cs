using System.Text.Json;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation.Tests;

public sealed class SaveContentReferenceTests
{
    [Fact]
    public void AuthoredSaveRecordsDefinitionReferencesAndCompatibilityInventory()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "GalaxyCommand.slnx")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        string packagePath = Path.Combine(repository.FullName, "content", "development", "galaxy-command.preview");
        GameSessionSetup setup = LoadPreview(packagePath);
        using var session = new GameSession(setup,
            new HierarchicalNavigationPlanner(setup.ConnectorTopology, new ChebyshevLocalTravelTimeEstimator(10)));
        var limits = new SaveJsonLimits(16_777_216, 128, 65_536, 100_000);
        CheckpointResult<InertSaveDocument> saved = GameSessionSaveCodec.Encode(session.CaptureCheckpoint().Value!,
            new(Guid.Empty, DateTimeOffset.UnixEpoch, "authored-save-test"), limits);
        Assert.True(saved.IsSuccess, saved.Failure?.Message);

        JsonElement root = saved.Value!.Root;
        Assert.True(root.GetProperty("compatibility").TryGetProperty("content", out JsonElement inventory));
        JsonElement package = Assert.Single(inventory.GetProperty("packages").EnumerateArray());
        Assert.Equal("galaxy-command.preview", package.GetProperty("id").GetString());
        Assert.NotEmpty(inventory.GetProperty("definitions").EnumerateArray());
        JsonElement checkpoint = root.GetProperty("checkpoint");
        foreach (JsonElement ship in checkpoint.GetProperty("runtimePolicies").GetProperty("shipDefinitions").EnumerateArray())
        {
            Assert.Equal(3, ship.EnumerateObject().Count());
            Assert.Equal("ship-design", QualifiedContentKey.Parse(ship.GetProperty("key").GetString()!).ContentKind.Value);
            Assert.Equal(ShipManeuverCapability.CurrentBehaviorVersion, ship.GetProperty("maneuverBehaviorVersion").GetInt32());
        }
        JsonElement relationships = checkpoint.GetProperty("relationships");
        Assert.Equal(JsonValueKind.String, relationships.GetProperty("standingPolicy").ValueKind);
        Assert.All(relationships.GetProperty("principals").EnumerateArray(),
            principal => Assert.Equal(2, principal.EnumerateObject().Count()));
        Assert.All(checkpoint.GetProperty("stations").GetProperty("setup").GetProperty("definitions")
            .GetProperty("stations").EnumerateArray(), station => Assert.Equal(JsonValueKind.String, station.ValueKind));
        Assert.NotEmpty(root.GetProperty("compatibility").GetProperty("systemBindings").EnumerateArray());

        GameSessionSetup independentSetup = LoadPreview(packagePath);
        using var definitionSource = new GameSession(independentSetup,
            new HierarchicalNavigationPlanner(independentSetup.ConnectorTopology, new ChebyshevLocalTravelTimeEstimator(10)));
        GameSessionCheckpoint supplied = definitionSource.CaptureCheckpoint().Value!;
        var context = new SaveContentContext(supplied.AuthoredContent!, supplied);
        Assert.NotSame(setup.AuthoredSaveContent!.Catalog, context.Content.Catalog);
        CheckpointResult<GameSession> admission = GameSessionSaveCodec.Restore(saved.Value, limits, context,
            dialogueDefinitions: independentSetup.DialogueDefinitions);
        Assert.True(admission.IsSuccess, admission.Failure?.Path + ": " + admission.Failure?.Message);
        using GameSession restored = admission.Value!;
        Assert.Equal(session.CaptureSnapshot().Stations.Select(station => station.Id),
            restored.CaptureSnapshot().Stations.Select(station => station.Id));
    }

    private static GameSessionSetup LoadPreview(string package)
    {
        StaticNewGameLoadResult result = StaticNewGameLoader.Load([package],
            PackageId.Create("galaxy-command.preview"), LocalContentId.Create("visual-preview"),
            GameSessionTestFixture.RootSeed, 2048, 2);
        Assert.True(result.IsSuccess);
        return result.Setup!;
    }
}
