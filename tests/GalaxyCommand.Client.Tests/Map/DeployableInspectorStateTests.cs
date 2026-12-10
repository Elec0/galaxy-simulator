using System.Globalization;
using GalaxyCommand.Client;
using GalaxyCommand.Content;
using GalaxyCommand.Simulation;

namespace GalaxyCommand.Client.Tests;

public sealed class DeployableInspectorStateTests
{
    private static readonly QualifiedContentKey Satellite = QualifiedContentKey.Create("test.core", "sensor-deployable", "satellite");
    private static readonly SystemId System = new(3);
    private static readonly ItemInstanceId First = new(11);
    private static readonly ItemInstanceId Second = new(12);

    [Fact]
    public void ConfirmCapturesExactItemPositionAndQueueChoiceThroughApplicationInput()
    {
        var state = new DeployableInspectorState();
        state.Refresh(Actions(), System);
        Assert.True(state.Begin(Second));
        Assert.Null(state.Confirm(OrderPlacement.ReplaceAll));
        Assert.True(state.SetCoordinates("-1234567890123456789", "42", CultureInfo.InvariantCulture));
        var command = Assert.IsType<DeploySensorCommand>(state.Confirm(OrderPlacement.Append));
        var input = new ApplicationInputBuffer();
        input.EnqueueGameplay(new(CommandSourceKind.Player, new("player")), command);

        var buffered = Assert.IsType<BufferedApplicationInput.Gameplay>(Assert.Single(input.Drain()));
        var submitted = Assert.IsType<DeploySensorCommand>(buffered.Command);
        Assert.Equal(new ShipId(2), submitted.ShipId);
        Assert.Equal(Second, submitted.ItemId);
        Assert.Equal(new SystemPosition(System, new(new(-1234567890123456789L), new(42))), submitted.Position);
        Assert.Equal(OrderPlacement.Append, submitted.Placement);
        Assert.Null(state.Confirm(OrderPlacement.Append));
    }

    [Fact]
    public void PointerAndCoordinateEditsShareOnePositionAndInvalidTextClearsIt()
    {
        var state = new DeployableInspectorState();
        state.Refresh(Actions(), System);
        Assert.True(state.Begin(First));
        var point = new SystemPosition(System, new(new(17), new(-4)));
        Assert.False(state.SetMapPosition(new(new SystemId(4), point.Position)));
        Assert.True(state.SetMapPosition(point));
        Assert.Equal(point, state.Position);
        Assert.False(state.SetCoordinates("9223372036854775808", "2", CultureInfo.InvariantCulture));
        Assert.Null(state.Position);
        Assert.Null(state.Confirm(OrderPlacement.ReplaceAll));
        Assert.True(state.SetCoordinates("8", "-3", CultureInfo.InvariantCulture));
        Assert.Equal(new SystemPosition(System, new(new(8), new(-3))), state.Confirm(OrderPlacement.ReplaceAll)!.Position);
    }

    [Theory]
    [InlineData("ship")]
    [InlineData("actor system")]
    [InlineData("map system")]
    [InlineData("galaxy")]
    [InlineData("item")]
    [InlineData("actor unavailable")]
    public void RefreshInvalidatesDraftWithoutSubstitutingShipItemOrSystem(string change)
    {
        var state = new DeployableInspectorState();
        state.Refresh(Actions(), System);
        Assert.True(state.Begin(First));
        Assert.True(state.SetMapPosition(new(System, new(new(1), new(2)))));
        DeployableActionPresentationSnapshot? changed = change switch
        {
            "ship" => Actions(ship: new(4)),
            "actor system" => Actions(system: new(4)),
            "item" => Actions(items: [new(Second, Satellite)]),
            "actor unavailable" => null,
            _ => Actions(),
        };
        SystemId? activeMap = change == "galaxy" ? null : change == "map system" ? new(4) : System;
        Assert.True(state.Refresh(changed, activeMap));
        Assert.Null(state.Confirm(OrderPlacement.ReplaceAll));
        Assert.Null(state.Position);
    }

    [Fact]
    public void PickupRequiresLatestEligibleInspectionAndPreservesExplicitQueueChoice()
    {
        var state = new DeployableInspectorState();
        var target = new EntityId(26);
        state.Refresh(Actions(targets: [target]), System);
        Assert.Null(state.Pickup(null, OrderPlacement.Append));
        Assert.Null(state.Pickup(new(27), OrderPlacement.Append));
        var command = Assert.IsType<PickupSensorCommand>(state.Pickup(target, OrderPlacement.ReplaceAll));
        Assert.Equal(new ShipId(2), command.ShipId);
        Assert.Equal(target, command.TargetEntityId);
        Assert.Equal(OrderPlacement.ReplaceAll, command.Placement);

        Assert.True(state.Begin(First));
        Assert.Null(state.Pickup(target, OrderPlacement.Append));
        state.Cancel();
        Assert.Equal(OrderPlacement.Append, state.Pickup(target, OrderPlacement.Append)!.Placement);
        state.Refresh(Actions(), System);
        Assert.Null(state.Pickup(target, OrderPlacement.Append));
    }

    private static DeployableActionPresentationSnapshot Actions(ShipId? ship = null, SystemId? system = null,
        IReadOnlyList<DeployableCargoItemSnapshot>? items = null, IReadOnlyList<EntityId>? targets = null) =>
        new(ship ?? new ShipId(2), system ?? System, items ?? [new(First, Satellite), new(Second, Satellite)], targets ?? []);
}
