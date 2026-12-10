using System.Globalization;
using GalaxyCommand.Content;
using GalaxyCommand.Simulation;

namespace GalaxyCommand.Client.Tests;

public sealed class SemanticMapProjectionTests
{
    [Fact]
    public void CaptureGroupsOnlyPermittedRecordsBySystemAndLocalizedKind()
    {
        using GameSession session = OpenPreview(out PrincipalId player);
        GamePresentationWorldSnapshot world = session.CapturePresentation(new(player, [], null, null, 1)).World;

        IReadOnlyList<SemanticMapGroup> groups = SemanticMapProjection.Capture(world, CultureInfo.InvariantCulture,
            Text, key => key.LocalId.Value);
        SemanticMapRecord[] records = groups.SelectMany(group => group.Records).ToArray();

        Assert.Equal(world.Systems.Count + world.Ships.Count + world.Stations.Count + world.Deployables.Count
            + world.CargoObjects.Count + world.ConnectorEndpoints.Count, records.Length);
        Assert.All(groups, group => Assert.All(group.Records, row =>
        {
            Assert.Equal(group.System, row.System);
            Assert.Equal(group.Kind, row.Identity.Kind);
        }));
        Assert.Equal(groups.OrderBy(group => group.SystemName, StringComparer.InvariantCulture)
            .ThenBy(group => group.KindName, StringComparer.InvariantCulture), groups);
        Assert.Contains(records, row => row.Identity.Kind == SemanticMapRecordKind.Station
            && row.DisplayName == "Aster Relay" && row.Observation == SensorObservationState.Live);
        Assert.Contains(records, row => row.Identity.Kind == SemanticMapRecordKind.Connector && row.Position is not null);
        Assert.All(world.Ships, ship => Assert.Contains(records, row =>
            row.Identity == new SemanticMapIdentity(SemanticMapRecordKind.Ship, ship.EntityId.Value) && row.ShipId == ship.Id));
        Assert.Empty(session.CommandRecords);
    }

    [Theory]
    [InlineData(SensorObservationState.Stale, "stale")]
    [InlineData(SensorObservationState.ConfirmedMissing, "confirmed_missing")]
    public void PersistentInspectionDescribesTheRetainedObservation(SensorObservationState observation, string state)
    {
        var record = new SemanticMapRecord(new(SemanticMapRecordKind.Station, 7), new(1), "Aster",
            new(new(1), new(new(10), new(-20))), "Aster Relay", observation, new(1250), null, null);

        string description = record.Inspect(Text);

        Assert.Contains("ui.observation." + state, description, StringComparison.Ordinal);
        Assert.Contains("ui.map.inspect_position(Aster,10,-20)", description, StringComparison.Ordinal);
        Assert.Contains("ui.map.inspect_observed(1.25)", description, StringComparison.Ordinal);
    }

    [Fact]
    public void SystemRowsNavigateWithoutActingAsAnObservedEntity()
    {
        using GameSession session = OpenPreview(out PrincipalId player);
        GamePresentationWorldSnapshot world = session.CapturePresentation(new(player, [], null, null, 1)).World;

        SemanticMapRecord system = SemanticMapProjection.Capture(world, CultureInfo.InvariantCulture,
            Text, key => key.LocalId.Value).SelectMany(group => group.Records).Single(row =>
                row.Identity.Kind == SemanticMapRecordKind.System && row.DisplayName == "Aster");

        Assert.Equal("ui.map.inspect_system(Aster)", system.Inspect(Text));
        Assert.Null(system.Observation);
        Assert.Null(system.Position);
    }

    private static string Text(string key, params (string Name, object Value)[] arguments) =>
        arguments.Length == 0 ? key : key + "(" + string.Join(",", arguments.Select(argument => argument.Value switch
        {
            SimulationDuration duration => (duration.Milliseconds / 1000m).ToString(CultureInfo.InvariantCulture),
            IFormattable scalar => scalar.ToString(null, CultureInfo.InvariantCulture),
            _ => argument.Value.ToString(),
        })) + ")";

    private static GameSession OpenPreview(out PrincipalId player)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GalaxyCommand.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        const string package = "galaxy-command.preview";
        StaticNewGameLoadResult loaded = StaticNewGameLoader.Load(
            [Path.Combine(root.FullName, "content", "development", package)], PackageId.Create(package),
            LocalContentId.Create("visual-preview"), RandomRootSeed.FromBytes(new byte[RandomRootSeed.ByteCount]), 128, 1);
        Assert.True(loaded.IsSuccess);
        GameSessionSetup setup = loaded.Setup!;
        player = setup.Relationships.PlayerPrincipalId;
        return new GameSession(setup, new HierarchicalNavigationPlanner(setup.ConnectorTopology,
            new ChebyshevLocalTravelTimeEstimator(millisecondsPerMapUnit: 10)));
    }
}
