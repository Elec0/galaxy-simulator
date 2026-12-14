using GalaxyCommand.Content;
using GalaxyCommand.Simulation;
using System.Globalization;

namespace GalaxyCommand.Simulation.Tests;

public sealed class StaticNewGameLoaderTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", true)]
    [InlineData("\"true\"", false)]
    public void ShipAutonomousCargoCollectionCanBeConfiguredWithAnExplicitBoolean(string authored, bool accepted)
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"galaxy-command-ship-cargo-{Guid.NewGuid():N}");
        string packageDirectory = Path.Combine(temporaryRoot, "galaxy-command.core");
        Directory.CreateDirectory(packageDirectory);
        try
        {
            string sourceDirectory = Path.Combine(FindRepositoryRoot(), "content", "built-in", "galaxy-command.core");
            foreach (string fileName in new[] { "package.json", "definitions.json", "minimal.json" })
                File.Copy(Path.Combine(sourceDirectory, fileName), Path.Combine(packageDirectory, fileName));
            string path = Path.Combine(packageDirectory, "definitions.json");
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"pickupRangeMeters\": 5000",
                $"\"pickupRangeMeters\": 5000, \"autonomousCargoCollection\": {authored}", StringComparison.Ordinal));

            StaticNewGameLoadResult result = BuiltInNewGame.Load(temporaryRoot,
                GameSessionTestFixture.RootSeed, 64, maximumDegreeOfParallelism: 2);

            Assert.Equal(accepted, result.IsSuccess);
            if (accepted)
                Assert.Equal(bool.Parse(authored), Assert.Single(result.Setup!.Ships).Design.AutonomousCargoCollection);
            else
                Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Path == "$definition.values.autonomousCargoCollection");
        }
        finally { Directory.Delete(temporaryRoot, recursive: true); }
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("18446744073709551615", true)]
    [InlineData("-1", false)]
    [InlineData("1.5", false)]
    [InlineData("\"10000\"", false)]
    [InlineData("18446744073709551616", false)]
    [InlineData(null, false)]
    public void SensorRadiusRequiresAnExplicitUnsignedIntegralValue(string? authored, bool accepted)
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"galaxy-command-sensor-content-{Guid.NewGuid():N}");
        string packageDirectory = Path.Combine(temporaryRoot, "galaxy-command.core");
        Directory.CreateDirectory(packageDirectory);
        try
        {
            string sourceDirectory = Path.Combine(FindRepositoryRoot(), "content", "built-in", "galaxy-command.core");
            foreach (string fileName in new[] { "package.json", "definitions.json", "minimal.json" })
                File.Copy(Path.Combine(sourceDirectory, fileName), Path.Combine(packageDirectory, fileName));
            string path = Path.Combine(packageDirectory, "definitions.json");
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"sensorRadiusMeters\": 10000,",
                authored is null ? string.Empty : $"\"sensorRadiusMeters\": {authored},", StringComparison.Ordinal));
            StaticNewGameLoadResult result = BuiltInNewGame.Load(temporaryRoot,
                GameSessionTestFixture.RootSeed, 64, maximumDegreeOfParallelism: 2);
            Assert.Equal(accepted, result.IsSuccess);
            if (accepted)
                Assert.Equal(ulong.Parse(authored!, CultureInfo.InvariantCulture),
                    Assert.Single(result.Setup!.Ships).Design.SensorRadiusUnits);
            else Assert.Null(result.Setup);
        }
        finally { Directory.Delete(temporaryRoot, recursive: true); }
    }

    [Fact]
    public void BuiltInMinimalScenarioLoadsThroughProductionPipeline()
    {
        string packageDirectory = Path.Combine(
            FindRepositoryRoot(),
            "content",
            "built-in",
            "galaxy-command.core");

        StaticNewGameLoadResult result = StaticNewGameLoader.Load(
            [packageDirectory],
            PackageId.Create("galaxy-command.core"),
            LocalContentId.Create("minimal"),
            RandomRootSeed.FromBytes(new byte[RandomRootSeed.ByteCount]),
            factRetentionCapacity: 1024,
            maximumDegreeOfParallelism: 2);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Diagnostics);
        GameSessionSetup setup = Assert.IsType<GameSessionSetup>(result.Setup);
        StarSystem system = Assert.Single(setup.Systems);
        Assert.Equal(new SystemId(1), system.Id);
        Assert.Equal("Initial System", system.Name);

        PrincipalDefinition principal = Assert.Single(setup.Relationships.Principals);
        Assert.Equal(new PrincipalId(1), principal.Id);
        Assert.Equal(new PrincipalContentId("player"), principal.ContentId);
        Assert.Equal("Player", principal.Name);
        Assert.Equal(principal.Id, setup.Relationships.PlayerPrincipalId);

        InitialShipSetup ship = Assert.Single(setup.Ships);
        Assert.Equal(new EntityId(1), ship.EntityId);
        Assert.Equal(new ShipId(1), ship.Id);
        Assert.Equal(new InventoryId(1), ship.CargoInventoryId);
        Assert.Equal(principal.Id, ship.PrincipalId);
        Assert.Equal(
            new SystemPosition(
                system.Id,
                new SpatialPosition(new SpatialCoordinate(0), new SpatialCoordinate(0))),
            ship.Position);
        Assert.Equal("Starter Ship", ship.Design.Name);
        Assert.Equal(new ConstructionDesignId(1), ship.Design.Id);
        Assert.Equal(new Quantity(100), ship.Design.CargoCapacity);
        Assert.Equal(10_000UL, ship.Design.SensorRadiusUnits);
        Assert.False(ship.Design.AutonomousCargoCollection);
        Assert.Equal(10_000UL, ship.Design.ManeuverCapability.BaseMassKilograms);
        Assert.Equal(
            10_000UL,
            ship.Design.ManeuverCapability.BaseAcceleration.MillimetersPerSecondSquared);
        Assert.Null(ship.Design.ManeuverCapability.CustomPassiveDeceleration);
        Assert.Equal(
            300_000UL,
            ship.Design.ManeuverCapability.MaximumSubCruiseSpeed.MillimetersPerSecond);
        Assert.Equal(
            1_000_000UL,
            ship.Design.ManeuverCapability.CruiseSpeed.MillimetersPerSecond);
        Assert.Equal(
            45_000UL,
            ship.Design.ManeuverCapability.TurnRate.MillidegreesPerSecond);
        Assert.Equal(10_000UL, ship.Design.ManeuverCapability.MovingSpoolDuration.Milliseconds);
        Assert.Equal(ShipHeading.Zero, ship.Heading);
        Assert.Equal(new CommandSourceId("local-player"), ship.BaseController.Id);

        AuthoredSaveContent authored = Assert.IsType<AuthoredSaveContent>(setup.AuthoredSaveContent);
        Assert.Same(result.Content, authored.Catalog);
        Assert.Equal(QualifiedContentKey.Parse("galaxy-command.core/principal/player"), authored.Principals[principal.Id]);
        Assert.Equal(QualifiedContentKey.Parse("galaxy-command.core/ship-design/starter-ship"), authored.Ships[ship.Design.Id]);
        Assert.Equal(QualifiedContentKey.Parse("galaxy-command.core/standing-policy/default-standing"), authored.StandingPolicy);
        Assert.Equal(system.Id, authored.Systems["initial-system"]);
        Assert.Empty(authored.Materials);

        StaticGalaxyLayoutEntry layout = Assert.Single(result.GalaxyLayout!);
        Assert.Equal(system.Id, layout.SystemId);
        Assert.Equal(0m, layout.X);
        Assert.Equal(0m, layout.Y);
    }

    [Fact]
    public void PlayerPresentationUsesTheAuthoredDesignKeyForAnObservedShip()
    {
        StaticNewGameLoadResult loaded = BuiltInNewGame.Load(
            Path.Combine(FindRepositoryRoot(), "content", "built-in"),
            GameSessionTestFixture.RootSeed, 64, maximumDegreeOfParallelism: 2);
        GameSessionSetup setup = Assert.IsType<GameSessionSetup>(loaded.Setup);
        using var session = new GameSession(setup, new HierarchicalNavigationPlanner(
            setup.ConnectorTopology, new ChebyshevLocalTravelTimeEstimator(10)));

        GamePresentationSnapshot captured = session.CapturePresentation(new(
            setup.Relationships.PlayerPrincipalId, [], null, null, 16));

        Assert.Equal(QualifiedContentKey.Parse("galaxy-command.core/ship-design/starter-ship"),
            Assert.Single(captured.World.Ships).DefinitionKey);
    }

    [Fact]
    public void ScenarioHeadingLoadsAndCanonicalizesOneRevolution()
    {
        string temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            $"galaxy-command-heading-content-{Guid.NewGuid():N}");
        string packageDirectory = Path.Combine(temporaryRoot, "galaxy-command.core");
        Directory.CreateDirectory(packageDirectory);
        try
        {
            string sourceDirectory = Path.Combine(
                FindRepositoryRoot(),
                "content",
                "built-in",
                "galaxy-command.core");
            foreach (string fileName in new[] { "package.json", "definitions.json", "minimal.json" })
            {
                File.Copy(
                    Path.Combine(sourceDirectory, fileName),
                    Path.Combine(packageDirectory, fileName));
            }

            string scenarioPath = Path.Combine(packageDirectory, "minimal.json");
            File.WriteAllText(
                scenarioPath,
                File.ReadAllText(scenarioPath).Replace(
                    "\"controllerSource\": \"local-player\"",
                    "\"controllerSource\": \"local-player\",\n        \"headingDegrees\": \"360\"",
                    StringComparison.Ordinal));

            StaticNewGameLoadResult result = BuiltInNewGame.Load(
                temporaryRoot,
                RandomRootSeed.FromBytes(new byte[RandomRootSeed.ByteCount]),
                factRetentionCapacity: 1024,
                maximumDegreeOfParallelism: 2);

            Assert.True(result.IsSuccess);
            Assert.Equal(
                ShipHeading.Zero,
                Assert.Single(result.Setup!.Ships).Heading);
        }
        finally
        {
            Directory.Delete(temporaryRoot, recursive: true);
        }
    }

    [Fact]
    public void BuiltInEntryPointSelectsTheApprovedCoreScenario()
    {
        string builtInContentDirectory = Path.Combine(
            FindRepositoryRoot(),
            "content",
            "built-in");

        StaticNewGameLoadResult result = BuiltInNewGame.Load(
            builtInContentDirectory,
            RandomRootSeed.FromBytes(new byte[RandomRootSeed.ByteCount]),
            factRetentionCapacity: 1024,
            maximumDegreeOfParallelism: 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            ["galaxy-command.core"],
            result.Content!.PackageOrder.Select(packageId => packageId.Value));
        Assert.Equal("minimal", Assert.Single(result.Content.Scenarios).Id.Value);
    }

    [Theory]
    [InlineData("built-in", "galaxy-command.core", "minimal")]
    [InlineData("development", "galaxy-command.preview", "visual-preview")]
    public void AuthoredPlayerSourceCanMoveAndCancelEveryStartingPlayerShip(string directory, string package, string scenario)
    {
        StaticNewGameLoadResult loaded = StaticNewGameLoader.Load(
            [Path.Combine(FindRepositoryRoot(), "content", directory, package)],
            PackageId.Create(package), LocalContentId.Create(scenario), GameSessionTestFixture.RootSeed,
            factRetentionCapacity: 1024, maximumDegreeOfParallelism: 2);
        Assert.True(loaded.IsSuccess);
        GameSessionSetup setup = Assert.IsType<GameSessionSetup>(loaded.Setup);
        using var session = new GameSession(setup, new HierarchicalNavigationPlanner(
            setup.ConnectorTopology, new ChebyshevLocalTravelTimeEstimator(10)));

        foreach (InitialShipSetup ship in setup.Ships.Where(ship => ship.PrincipalId == setup.Relationships.PlayerPrincipalId))
        {
            var destination = new SystemPosition(ship.Position.SystemId,
                new SpatialPosition(new(ship.Position.Position.X.Units + 100), ship.Position.Position.Y));
            GameplayCommandRecord move = session.SubmitCommand(setup.PlayerCommandSource,
                new MoveShipCommand(ship.Id, new NavigationDestination.Position(destination), OrderPlacement.ReplaceAll));
            Assert.Equal(CommandResultStatus.Accepted, move.Result.Status);
            ShipOrderSnapshot order = session.CaptureSnapshot().Ships.Single(actor => actor.Id == ship.Id).CurrentOrder!;
            GameplayCommandRecord cancel = session.SubmitCommand(setup.PlayerCommandSource,
                new CancelShipOrderCommand(ship.Id, order.Id));
            Assert.Equal(CommandResultStatus.Accepted, cancel.Result.Status);
            Assert.Equal(ShipOrderStatus.Cancelled, session.CaptureSnapshot().Ships.Single(actor => actor.Id == ship.Id).CurrentOrder!.Status);
        }
    }

    [Fact]
    public void DevelopmentPreviewScenarioComposesCanonicalConnectorTopology()
    {
        string packageDirectory = Path.Combine(
            FindRepositoryRoot(),
            "content",
            "development",
            "galaxy-command.preview");

        StaticNewGameLoadResult result = StaticNewGameLoader.Load(
            [packageDirectory],
            PackageId.Create("galaxy-command.preview"),
            LocalContentId.Create("visual-preview"),
            RandomRootSeed.FromBytes(new byte[RandomRootSeed.ByteCount]),
            factRetentionCapacity: 1024,
            maximumDegreeOfParallelism: 2);

        Assert.True(result.IsSuccess);
        GameSessionSetup setup = Assert.IsType<GameSessionSetup>(result.Setup);
        Assert.Equal(3, setup.Systems.Count);
        Assert.Equal(4, setup.ConnectorTopology.Endpoints.Count);
        Assert.Equal(4, setup.ConnectorTopology.Connections.Count);
        Assert.Equal(
            [1u, 2u, 3u, 4u],
            setup.ConnectorTopology.Endpoints.Select(endpoint => endpoint.Id.Value));
        Assert.Equal(
            [1u, 2u, 3u, 4u],
            setup.ConnectorTopology.Connections.Select(connection => connection.Id.Value));
        Assert.All(
            setup.ConnectorTopology.Connections,
            connection => Assert.True(connection.Duration.Milliseconds > 0));
    }

    [Fact]
    public void InvalidBuiltInScenarioPublishesNeitherContentNorSetup()
    {
        string temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            $"galaxy-command-static-new-game-{Guid.NewGuid():N}");
        string packageDirectory = Path.Combine(temporaryRoot, "galaxy-command.core");
        Directory.CreateDirectory(packageDirectory);
        try
        {
            string sourceDirectory = Path.Combine(
                FindRepositoryRoot(),
                "content",
                "built-in",
                "galaxy-command.core");
            foreach (string fileName in new[] { "package.json", "definitions.json", "minimal.json" })
            {
                File.Copy(
                    Path.Combine(sourceDirectory, fileName),
                    Path.Combine(packageDirectory, fileName));
            }

            string scenarioPath = Path.Combine(packageDirectory, "minimal.json");
            File.WriteAllText(
                scenarioPath,
                File.ReadAllText(scenarioPath).Replace(
                    "\"system\": \"initial-system\"",
                    "\"system\": \"missing-system\"",
                    StringComparison.Ordinal));

            StaticNewGameLoadResult result = BuiltInNewGame.Load(
                temporaryRoot,
                RandomRootSeed.FromBytes(new byte[RandomRootSeed.ByteCount]),
                factRetentionCapacity: 1024,
                maximumDegreeOfParallelism: 2);

            Assert.False(result.IsSuccess);
            Assert.Null(result.Content);
            Assert.Null(result.Setup);
            Assert.Null(result.GalaxyLayout);
            Assert.Contains(
                result.Diagnostics,
                diagnostic => diagnostic.Path.EndsWith(".system", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(temporaryRoot, recursive: true);
        }
    }

    [Fact]
    public void ZeroAuthoredManeuverMassRejectsTheCompleteSetupAtItsFieldPath()
    {
        string temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            $"galaxy-command-maneuver-content-{Guid.NewGuid():N}");
        string packageDirectory = Path.Combine(temporaryRoot, "galaxy-command.core");
        Directory.CreateDirectory(packageDirectory);
        try
        {
            string sourceDirectory = Path.Combine(
                FindRepositoryRoot(),
                "content",
                "built-in",
                "galaxy-command.core");
            foreach (string fileName in new[] { "package.json", "definitions.json", "minimal.json" })
            {
                File.Copy(
                    Path.Combine(sourceDirectory, fileName),
                    Path.Combine(packageDirectory, fileName));
            }

            string definitionsPath = Path.Combine(packageDirectory, "definitions.json");
            File.WriteAllText(
                definitionsPath,
                File.ReadAllText(definitionsPath).Replace(
                    "\"baseMassKilograms\": 10000",
                    "\"baseMassKilograms\": 0",
                    StringComparison.Ordinal));

            StaticNewGameLoadResult result = BuiltInNewGame.Load(
                temporaryRoot,
                RandomRootSeed.FromBytes(new byte[RandomRootSeed.ByteCount]),
                factRetentionCapacity: 1024,
                maximumDegreeOfParallelism: 2);

            Assert.False(result.IsSuccess);
            Assert.Null(result.Setup);
            Assert.Contains(
                result.Diagnostics,
                diagnostic => diagnostic.Path == "$definition.values.baseMassKilograms");
        }
        finally
        {
            Directory.Delete(temporaryRoot, recursive: true);
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GalaxyCommand.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root could not be located.");
    }
}
