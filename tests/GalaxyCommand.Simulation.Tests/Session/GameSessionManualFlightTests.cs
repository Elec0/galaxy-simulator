using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class GameSessionManualFlightTests
{
    [Fact]
    public void TakingControlSuspendsWorkWithoutChangingHeadingOrVelocity()
    {
        using GameSession session = GameSessionTestFixture.Create();
        Move(session, 1000, OrderPlacement.ReplaceAll);
        Move(session, 2000, OrderPlacement.Append);
        session.AdvanceTo(new SimulationTime(1000));
        GameShipSnapshot before = Assert.Single(session.CaptureSnapshot().Ships);

        ExpectAccepted(session, new TakeManualFlightControlCommand(GameSessionTestFixture.Ship));

        GameShipSnapshot during = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(GameSessionTestFixture.Ship, session.ManualFlight?.ShipId);
        Assert.Equal(before.Heading, during.Heading);
        Assert.Equal(before.Velocity, during.Velocity);
        Assert.Equal(2, during.SuspendedOrders.Count);
        Assert.Null(during.CurrentOrder);
    }

    [Fact]
    public void ReplacingAndAppendingWhileFlyingDefersNewOrdersUntilRelease()
    {
        using GameSession session = GameSessionTestFixture.Create();
        Move(session, 1000, OrderPlacement.ReplaceAll);
        ExpectAccepted(session, new TakeManualFlightControlCommand(GameSessionTestFixture.Ship));

        Move(session, 2000, OrderPlacement.ReplaceAll);
        Move(session, 3000, OrderPlacement.Append);

        GameShipSnapshot during = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Null(during.CurrentOrder);
        Assert.Equal([GameSessionTestFixture.Destination(2000, 0), GameSessionTestFixture.Destination(3000, 0)],
            during.SuspendedOrders.Select(order => order.Destination));

        ExpectAccepted(session, new ReleaseManualFlightControlCommand(GameSessionTestFixture.Ship));

        GameShipSnapshot after = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Null(session.ManualFlight);
        Assert.Equal(GameSessionTestFixture.Destination(2000, 0), after.CurrentOrder?.Destination);
        Assert.Equal(GameSessionTestFixture.Destination(3000, 0), Assert.Single(after.QueuedOrders).Destination);
    }

    [Fact]
    public void SaveRoundTripRestoresThrottleAndSuspendedOrdersWithoutHeldFlightKeys()
    {
        using GameSession session = GameSessionTestFixture.Create(navigation:
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        Move(session, 2000, OrderPlacement.ReplaceAll);
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward | ManualFlightInput.TurnRight));
        session.AdvanceTo(new SimulationTime(1000));
        ManualFlightSnapshot before = session.ManualFlight!;
        Assert.True(before.TargetVelocityMillimetersPerSecond > 0);
        ShipHeading headingBefore = Assert.Single(session.CaptureSnapshot().Ships).Heading;

        using GameSession restored = RoundTrip(session);

        Assert.Equal(before, restored.ManualFlight);
        Assert.Single(Assert.Single(restored.CaptureSnapshot().Ships).SuspendedOrders);
        restored.AdvanceTo(new SimulationTime(2000));
        Assert.Equal(before, restored.ManualFlight);
        Assert.Equal(headingBefore, Assert.Single(restored.CaptureSnapshot().Ships).Heading);
    }

    [Fact]
    public void ThrottleReductionKeepsThrustWhileTheShipIsStillBelowItsTarget()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(1000));
        long before = NoseVelocity(Assert.Single(session.CaptureSnapshot().Ships));

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.ReverseOrBrake));
        session.AdvanceTo(new SimulationTime(1100));

        Assert.True(NoseVelocity(Assert.Single(session.CaptureSnapshot().Ships)) > before);
        Assert.Equal(270_000, session.ManualFlight?.TargetVelocityMillimetersPerSecond);
    }

    [Fact]
    public void RemovingThePilotedShipExposesItsLastPositionAndClearsControl()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(1000));
        SystemPosition? position = Assert.Single(session.CaptureSnapshot().Ships).Position;

        Assert.IsType<EntityRemovalResult.Removed>(session.RemoveEntity(new EntityRemovalRequest(
            GameSessionTestFixture.Entity, EntityRemovalReason.Destroyed, EntityCargoDisposition.DiscardCargo)));

        Assert.Null(session.ManualFlight);
        Assert.Equal(ship, session.LastManualFlightLoss?.ShipId);
        Assert.Equal(position, session.LastManualFlightLoss?.LastPosition);
        Assert.Equal("controlled-ship-destroyed", session.LastManualFlightLoss?.Reason);
    }

    [Fact]
    public void FullStopFinishesWithNoDriftAndAllowsStrafingAgain()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.StrafeRight));
        session.AdvanceTo(new SimulationTime(1000));
        Assert.NotEqual(ShipVelocity.Zero, Assert.Single(session.CaptureSnapshot().Ships).Velocity);

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.FullStop));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.None));
        session.AdvanceTo(new SimulationTime(5000));
        Assert.Equal(ShipVelocity.Zero, Assert.Single(session.CaptureSnapshot().Ships).Velocity);

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.StrafeLeft));
        session.AdvanceTo(new SimulationTime(6000));
        Assert.NotEqual(ShipVelocity.Zero, Assert.Single(session.CaptureSnapshot().Ships).Velocity);
    }

    [Fact]
    public void SwitchPreservesControlOnRejectionAndUsesTheNewShipsThrottleRangeOnSuccess()
    {
        ShipId first = GameSessionTestFixture.Ship;
        ShipId second = new(2);
        var secondDesign = new ShipDesign(new ConstructionDesignId(2), "Slower Ship", new ConstructionRecipe([], new Work(1)),
            new Quantity(10), new ShipManeuverCapability(10_000, ManeuverAcceleration.ParseMetersPerSecondSquared("10"), null,
                ManeuverSpeed.ParseMetersPerSecond("100"), ManeuverSpeed.ParseMetersPerSecond("1000"),
                ManeuverTurnRate.ParseDegreesPerSecond("45"), new SimulationDuration(10_000)),
            sensorRadiusUnits: 10_000, pickupRangeUnits: 5_000);
        var setup = new GameSessionSetup([new StarSystem(GameSessionTestFixture.System, "Test System")],
            [new(GameSessionTestFixture.Entity, first, GameSessionTestFixture.CargoInventory, GameSessionTestFixture.Principal,
                GameSessionTestFixture.Design, GameSessionTestFixture.Position(0, 0), GameSessionTestFixture.PlayerController),
            new(new EntityId(2), second, new InventoryId(2), GameSessionTestFixture.Principal, secondDesign,
                GameSessionTestFixture.Position(1000, 0), GameSessionTestFixture.PlayerController)],
            GameSessionTestFixture.Relationships, GameSessionTestFixture.RootSeed, 256, playerCommandSource: GameSessionTestFixture.Player);
        using GameSession session = new(setup, new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        ExpectAccepted(session, new TakeManualFlightControlCommand(first));
        ExpectAccepted(session, new SetManualFlightModeCommand(first, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(first, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(500));
        Assert.Equal(150_000, session.ManualFlight?.TargetVelocityMillimetersPerSecond);

        Assert.Equal(CommandResultStatus.Rejected, session.SubmitCommand(GameSessionTestFixture.Player,
            new TakeManualFlightControlCommand(new ShipId(999))).Result.Status);
        Assert.Equal(first, session.ManualFlight?.ShipId);

        var script = new CommandSource(CommandSourceKind.Script, new CommandSourceId("test-lock"));
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(script,
            new BeginScriptedOverrideCommand(second, new ActorOverrideReasonId("test-lock"), default)).Result.Status);
        Assert.Equal(CommandResultStatus.Rejected, session.SubmitCommand(GameSessionTestFixture.Player,
            new TakeManualFlightControlCommand(second)).Result.Status);
        Assert.Equal(first, session.ManualFlight?.ShipId);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(script,
            new EndScriptedOverrideCommand(second, ScriptedOverrideReleasePolicy.CancelOutstanding, new ActorControlRevision(1))).Result.Status);

        ExpectAccepted(session, new TakeManualFlightControlCommand(second));
        session.AdvanceTo(new SimulationTime(1000));
        Assert.Equal(new ManualFlightSnapshot(second, ManualFlightMode.Throttle, 0), session.ManualFlight);
        ExpectAccepted(session, new SetManualFlightInputCommand(second, ManualFlightInput.Forward));
        session.AdvanceTo(new SimulationTime(1500));
        Assert.Equal(50_000, session.ManualFlight?.TargetVelocityMillimetersPerSecond);
    }

    [Fact]
    public void CoordinateLimitStopsAtLastLegalTimeAndKeepsThrottleControl()
    {
        const long coordinateLimit = 1L << 50;
        ShipId ship = GameSessionTestFixture.Ship;
        using GameSession session = CreateNearCoordinateLimit(coordinateLimit - 1);
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightModeCommand(ship, ManualFlightMode.Throttle));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));

        SimulationTime requested = new(2000);
        session.AdvanceTo(requested);

        ManualFlightBoundaryStop stop = Assert.IsType<ManualFlightBoundaryStop>(session.LastManualFlightBoundaryStop);
        GameShipSnapshot atLimit = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.True(stop.Time < requested);
        Assert.Equal(stop.Time, session.CurrentTime);
        Assert.Equal(stop.Position, atLimit.Position);
        Assert.Equal(coordinateLimit, stop.Position.Position.X.Units);
        Assert.Equal(ShipHeading.Zero, atLimit.Heading);
        Assert.Equal(ShipVelocity.Zero, atLimit.Velocity);
        Assert.Equal(new ManualFlightSnapshot(ship, ManualFlightMode.Throttle, 0), session.ManualFlight);

        using GameSession restored = RoundTrip(session);
        Assert.Equal(session.ManualFlight, restored.ManualFlight);
        Assert.Equal(stop.Position, Assert.Single(restored.CaptureSnapshot().Ships).Position);
        ExpectAccepted(restored, new SetManualFlightInputCommand(ship, ManualFlightInput.ReverseOrBrake));
        restored.AdvanceTo(new SimulationTime(3000));
        GameShipSnapshot afterReverse = Assert.Single(restored.CaptureSnapshot().Ships);
        Assert.True(afterReverse.Position!.Value.Position.X.Units < coordinateLimit);
    }

    [Fact]
    public void RepeatedOutwardPressAtTheExactEdgePublishesADistinctStop()
    {
        using GameSession session = CreateNearCoordinateLimit(1L << 50);
        ShipId ship = GameSessionTestFixture.Ship;
        ExpectAccepted(session, new TakeManualFlightControlCommand(ship));
        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));
        ManualFlightBoundaryStop first = Assert.IsType<ManualFlightBoundaryStop>(session.LastManualFlightBoundaryStop);

        ExpectAccepted(session, new SetManualFlightInputCommand(ship, ManualFlightInput.Forward));

        ManualFlightBoundaryStop second = Assert.IsType<ManualFlightBoundaryStop>(session.LastManualFlightBoundaryStop);
        Assert.Equal(first, second);
        Assert.NotSame(first, second);
        Assert.Equal(SimulationTime.Zero, session.CurrentTime);
    }

    private static GameSession CreateNearCoordinateLimit(long x)
    {
        var setup = new GameSessionSetup([new StarSystem(GameSessionTestFixture.System, "Test System")],
            [new(GameSessionTestFixture.Entity, GameSessionTestFixture.Ship, GameSessionTestFixture.CargoInventory, GameSessionTestFixture.Principal,
                GameSessionTestFixture.Design, GameSessionTestFixture.Position(x, 0), GameSessionTestFixture.PlayerController)],
            GameSessionTestFixture.Relationships, GameSessionTestFixture.RootSeed, 256, playerCommandSource: GameSessionTestFixture.Player);
        return new GameSession(setup, new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
    }

    private static GameSession RoundTrip(GameSession session)
    {
        var limits = new SaveJsonLimits(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "manual-flight");
        CheckpointResult<InertSaveDocument> encoded = SaveContentTestFixture.Encode(session, metadata, limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Message);
        CheckpointResult<GameSession> decoded = SaveContentTestFixture.Restore(encoded.Value!, limits, session);
        Assert.True(decoded.IsSuccess, decoded.Failure?.Message);
        return decoded.Value!;
    }

    private static long NoseVelocity(GameShipSnapshot ship) => ManualFlightMotion.ForwardVelocity(
        new ShipKinematicState(ship.Position!.Value, ship.Velocity, ship.Heading));

    private static void Move(GameSession session, long x, OrderPlacement placement) => ExpectAccepted(session,
        new MoveShipCommand(GameSessionTestFixture.Ship, GameSessionTestFixture.Destination(x, 0), placement));

    private static void ExpectAccepted(GameSession session, GameplayCommand command)
    {
        CommandResult result = session.SubmitCommand(GameSessionTestFixture.Player, command).Result;
        Assert.True(result.Status == CommandResultStatus.Accepted, result.Reason);
    }
}
