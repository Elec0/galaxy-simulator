namespace GalaxyCommand.Simulation.Tests;

public sealed class GameSessionFlyThroughOrderTests
{
    private static readonly ShipId Ship = GameSessionTestFixture.Ship;
    private static readonly CommandSource Player = GameSessionTestFixture.Player;

    [Fact]
    public void FlyThroughAppendReplansWithoutResettingMotionAndPromotesAtTheWaypointAfterRestore()
    {
        using GameSession live = GameSessionTestFixture.Create(navigation:
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        Move(live, 100, 0, OrderPlacement.ReplaceAll);
        live.AdvanceTo(new SimulationTime(1_000));
        GameShipSnapshot moving = GetShip(live);
        Move(live, 100, 100, OrderPlacement.Append, flyThroughPrevious: true);
        GameShipSnapshot extended = GetShip(live);
        Assert.Equal(moving.Position, extended.Position);
        Assert.Equal(moving.Velocity, extended.Velocity);
        Assert.Equal(moving.CurrentOrder!.Id, extended.CurrentOrder!.Id);

        var limits = new SaveJsonLimits(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "fly-through-chain");
        CheckpointResult<InertSaveDocument> encoded = SaveContentTestFixture.Encode(live, metadata, limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Message);
        CheckpointResult<GameSession> restored = SaveContentTestFixture.Restore(encoded.Value!, limits, live);
        Assert.True(restored.IsSuccess, restored.Failure?.Message);
        using GameSession session = restored.Value!;

        AdvanceToWaypoint(session);
        GameShipSnapshot waypoint = GetShip(session);
        Assert.Equal(extended.Maneuver!.MotionId, waypoint.Maneuver!.MotionId);
        Assert.Equal(GameSessionTestFixture.Destination(100, 100), waypoint.CurrentOrder!.Destination);
        Assert.NotEqual(ShipVelocity.Zero, waypoint.Velocity);
        Assert.Contains(session.ReadFactsAfter(null, 128).Facts,
            item => item.Fact is ShipWaypointArrivedFact fact && fact.OrderId == moving.CurrentOrder.Id);

        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);
        Assert.Equal(ShipOrderStatus.Completed, GetShip(session).CurrentOrder!.Status);
        Assert.Equal(GameSessionTestFixture.Position(100, 100), GetShip(session).Position);
        Assert.Equal(ShipVelocity.Zero, GetShip(session).Velocity);
    }

    [Fact]
    public void SuspendedFlyThroughEditsBeginOnlyOnReleaseAndStopAtTheLastMove()
    {
        using GameSession session = GameSessionTestFixture.Create();
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(Player, new TakeManualFlightControlCommand(Ship)).Result.Status);
        Move(session, 100, 0, OrderPlacement.ReplaceAll);
        Move(session, 100, 100, OrderPlacement.Append, flyThroughPrevious: true);
        Move(session, 200, 100, OrderPlacement.Append, flyThroughPrevious: true);
        session.AdvanceTo(new SimulationTime(2_000));
        Assert.Equal(GameSessionTestFixture.Position(0, 0), GetShip(session).Position);
        Assert.Empty(session.ReadFactsAfter(null, 128).Facts.Select(entry => entry.Fact).OfType<ShipWaypointArrivedFact>());
        Assert.NotNull(session.ManualFlight);

        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(Player, new ReleaseManualFlightControlCommand(Ship)).Result.Status);
        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);
        GameShipSnapshot arrived = GetShip(session);
        Assert.Equal(GameSessionTestFixture.Position(200, 100), arrived.Position);
        Assert.Equal(ShipVelocity.Zero, arrived.Velocity);
        Assert.Equal(ShipOrderStatus.Completed, arrived.CurrentOrder!.Status);
        ShipWaypointArrivedFact[] crossings = session.ReadFactsAfter(null, 128).Facts
            .Select(entry => entry.Fact).OfType<ShipWaypointArrivedFact>().ToArray();
        Assert.Equal(2, crossings.Length);
        Assert.Equal(crossings[0].MotionId, crossings[1].MotionId);
    }

    [Fact]
    public void CancellingASelectedQueuedNodeReplansBeforeAnyStaleWaypointCanFire()
    {
        using GameSession session = GameSessionTestFixture.Create();
        Move(session, 100, 0, OrderPlacement.ReplaceAll);
        Move(session, 100, 100, OrderPlacement.Append, flyThroughPrevious: true);
        Move(session, 200, 0, OrderPlacement.Append, flyThroughPrevious: true);
        session.AdvanceTo(new SimulationTime(1_000));
        GameShipSnapshot before = GetShip(session);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(Player,
            new CancelShipOrderCommand(Ship, new ShipOrderId(2))).Result.Status);
        GameShipSnapshot replanned = GetShip(session);
        Assert.Equal(before.Position, replanned.Position);
        Assert.Equal(before.Velocity, replanned.Velocity);
        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);

        ShipWaypointArrivedFact crossing = Assert.Single(session.ReadFactsAfter(null, 128).Facts
            .Select(entry => entry.Fact).OfType<ShipWaypointArrivedFact>());
        Assert.Equal(GameSessionTestFixture.Position(100, 0), crossing.Waypoint);
        Assert.Equal(GameSessionTestFixture.Position(200, 0), GetShip(session).Position);
        Assert.Equal(ShipVelocity.Zero, GetShip(session).Velocity);
    }

    [Fact]
    public void HeadingAndUnmarkedOrdersKeepTheirStopsBeforeMarkedMoves()
    {
        using GameSession session = GameSessionTestFixture.Create();
        var heading = new ShipHeading(90_000);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(Player, new MoveShipCommand(Ship,
            GameSessionTestFixture.Destination(100, 0), OrderPlacement.ReplaceAll, heading)).Result.Status);
        MotionId firstMotion = GetShip(session).Maneuver!.MotionId;
        Move(session, 100, 100, OrderPlacement.Append, flyThroughPrevious: true);
        Move(session, 200, 100, OrderPlacement.Append);
        Assert.Equal(firstMotion, GetShip(session).Maneuver!.MotionId);

        GameSessionTestFixture.AdvanceCurrentMovement(session);
        GameShipSnapshot firstStop = GetShip(session);
        Assert.Equal(GameSessionTestFixture.Position(100, 0), firstStop.Position);
        Assert.Equal(ShipVelocity.Zero, firstStop.Velocity);
        Assert.Equal(heading, firstStop.Heading);

        GameSessionTestFixture.AdvanceCurrentMovement(session);
        GameShipSnapshot secondStop = GetShip(session);
        Assert.Equal(GameSessionTestFixture.Position(100, 100), secondStop.Position);
        Assert.Equal(ShipVelocity.Zero, secondStop.Velocity);
        Assert.Empty(session.ReadFactsAfter(null, 128).Facts.Select(entry => entry.Fact).OfType<ShipWaypointArrivedFact>());
    }

    [Fact]
    public void CrossSystemAppendStopsBeforeTheConnectorThenJoinsDestinationSystemMoves()
    {
        SystemId origin = GameSessionTestFixture.System;
        var remote = new SystemId(2);
        SystemPosition Endpoint(SystemId system, long x) => new(system, new SpatialPosition(new SpatialCoordinate(x), new SpatialCoordinate(0)));
        var sourceEndpoint = new ConnectorEndpointId(1);
        var destinationEndpoint = new ConnectorEndpointId(2);
        var topology = new ConnectorTopology([new ConnectorEndpoint(sourceEndpoint, Endpoint(origin, 200)),
            new ConnectorEndpoint(destinationEndpoint, Endpoint(remote, 0))],
            [new TransitConnection(new TransitConnectionId(1), sourceEndpoint, destinationEndpoint, new SimulationDuration(50))]);
        var setup = new GameSessionSetup([new StarSystem(origin, "Origin"), new StarSystem(remote, "Remote")],
            [new InitialShipSetup(GameSessionTestFixture.Entity, Ship, GameSessionTestFixture.CargoInventory,
                GameSessionTestFixture.Principal, GameSessionTestFixture.Design, Endpoint(origin, 0), GameSessionTestFixture.PlayerController)],
            topology, [], GameSessionTestFixture.Relationships, GameSessionTestFixture.RootSeed, factRetentionCapacity: 128,
            playerCommandSource: Player);
        using var session = new GameSession(setup, new HierarchicalNavigationPlanner(topology, new ChebyshevLocalTravelTimeEstimator(100)));

        Move(session, 100, 0, OrderPlacement.ReplaceAll);
        AppendRemote(100);
        AppendRemote(200);
        GameSessionTestFixture.AdvanceCurrentMovement(session);
        Assert.Equal(Endpoint(origin, 100), GetShip(session).Position);
        Assert.Equal(ShipVelocity.Zero, GetShip(session).Velocity);
        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);

        ShipWaypointArrivedFact crossing = Assert.Single(session.ReadFactsAfter(null, 128).Facts
            .Select(entry => entry.Fact).OfType<ShipWaypointArrivedFact>());
        Assert.Equal(Endpoint(remote, 100), crossing.Waypoint);
        Assert.Equal(Endpoint(remote, 200), GetShip(session).Position);
        Assert.Equal(ShipVelocity.Zero, GetShip(session).Velocity);

        void AppendRemote(long x) => Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(Player,
            new MoveShipCommand(Ship, new NavigationDestination.Position(Endpoint(remote, x)), OrderPlacement.Append,
                requestedHeading: null, flyThroughPrevious: true)).Result.Status);
    }

    [Fact]
    public void MarkedAppendCanBecomeTheFirstMoveWhileCoasting()
    {
        using GameSession session = GameSessionTestFixture.Create();
        Move(session, 100, 0, OrderPlacement.ReplaceAll);
        session.AdvanceTo(new SimulationTime(500));
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(Player,
            new CancelShipOrderCommand(Ship, GetShip(session).CurrentOrder!.Id)).Result.Status);
        GameShipSnapshot coasting = GetShip(session);
        Assert.NotEqual(ShipVelocity.Zero, coasting.Velocity);
        Move(session, 100, 100, OrderPlacement.Append, flyThroughPrevious: true);
        Assert.Equal(coasting.Position, GetShip(session).Position);
        Assert.Equal(coasting.Velocity, GetShip(session).Velocity);
        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);
        Assert.Equal(GameSessionTestFixture.Position(100, 100), GetShip(session).Position);
    }

    private static void AdvanceToWaypoint(GameSession session)
    {
        while (!session.ReadFactsAfter(null, 128).Facts.Any(entry => entry.Fact is ShipWaypointArrivedFact))
        {
            GameShipSnapshot ship = GetShip(session);
            Assert.Equal(ShipOrderStatus.Active, ship.CurrentOrder!.Status);
            session.AdvanceTo(ship.Maneuver!.NextBoundary!.Timestamp);
        }
    }

    private static void Move(GameSession session, long x, long y, OrderPlacement placement, bool flyThroughPrevious = false) =>
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(Player,
            new MoveShipCommand(Ship, GameSessionTestFixture.Destination(x, y), placement, requestedHeading: null,
                flyThroughPrevious: flyThroughPrevious)).Result.Status);

    private static GameShipSnapshot GetShip(GameSession session) => Assert.Single(session.CaptureSnapshot().Ships);
}
