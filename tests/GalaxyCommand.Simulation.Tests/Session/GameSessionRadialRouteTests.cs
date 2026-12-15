namespace GalaxyCommand.Simulation.Tests;

public sealed class GameSessionRadialRouteTests
{
    [Fact]
    public void StraightAutomaticAndManualCruiseUseIdenticalEntryAndRampMotion()
    {
        using GameSession automatic = GameSessionTestFixture.Create();
        using GameSession manual = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        CommandSource player = GameSessionTestFixture.Player;
        Assert.Equal(CommandResultStatus.Accepted, automatic.SubmitCommand(player,
            new MoveShipCommand(ship, GameSessionTestFixture.Destination(100_000, 0), OrderPlacement.ReplaceAll)).Result.Status);
        Assert.Equal(CommandResultStatus.Accepted, manual.SubmitCommand(player, new TakeManualFlightControlCommand(ship)).Result.Status);
        Assert.Equal(CommandResultStatus.Accepted, manual.SubmitCommand(player, new ToggleManualCruiseCommand(ship)).Result.Status);

        ulong entry = Assert.Single(automatic.CaptureSnapshot().Ships).Maneuver!.NextBoundary!.Timestamp.Milliseconds;
        foreach (ulong sample in new[] { entry - 1, entry, entry + 7, entry + 1_025, entry + 4_000 })
        {
            automatic.AdvanceTo(new(sample));
            manual.AdvanceTo(new(sample));
            GameShipSnapshot expected = Assert.Single(manual.CaptureSnapshot().Ships);
            GameShipSnapshot actual = Assert.Single(automatic.CaptureSnapshot().Ships);
            Assert.Equal(expected.Position, actual.Position);
            Assert.Equal(expected.Velocity, actual.Velocity);
            Assert.Equal(expected.Heading, actual.Heading);
        }
    }

    [Fact]
    public void ReleasingAMovingShipAtItsQueuedDestinationStillPlansATerminalStop()
    {
        using GameSession session = GameSessionTestFixture.Create();
        ShipId ship = GameSessionTestFixture.Ship;
        CommandSource player = GameSessionTestFixture.Player;
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(player, new TakeManualFlightControlCommand(ship)).Result.Status);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(player,
            new SetManualFlightInputCommand(ship, ManualFlightInput.Forward)).Result.Status);
        session.AdvanceTo(new(2_000));
        GameShipSnapshot flying = Assert.Single(session.CaptureSnapshot().Ships);
        var destination = Assert.IsType<SystemPosition>(flying.Position);
        Assert.NotEqual(ShipVelocity.Zero, flying.Velocity);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(player,
            new MoveShipCommand(ship, new NavigationDestination.Position(destination), OrderPlacement.ReplaceAll)).Result.Status);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(player, new ReleaseManualFlightControlCommand(ship)).Result.Status);

        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);
        GameShipSnapshot arrived = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(ShipOrderStatus.Completed, arrived.CurrentOrder?.Status);
        Assert.Equal(destination, arrived.Position);
        Assert.Equal(ShipVelocity.Zero, arrived.Velocity);
    }

    [Fact]
    public void AutomaticCruiseEntersContinuouslyAndRestoresTheSelectedRoute()
    {
        using GameSession session = GameSessionTestFixture.Create(navigation:
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        CommandResult result = session.SubmitCommand(GameSessionTestFixture.Player,
            new MoveShipCommand(GameSessionTestFixture.Ship,
                GameSessionTestFixture.Destination(100_000, 0), OrderPlacement.ReplaceAll)).Result;
        Assert.Equal(CommandResultStatus.Accepted, result.Status);

        GameShipSnapshot ship = Assert.Single(session.CaptureSnapshot().Ships);
        SimulationTime entersAt = ship.Maneuver!.NextBoundary!.Timestamp;
        session.AdvanceTo(new SimulationTime(entersAt.Milliseconds - 1));
        ShipVelocity before = Assert.Single(session.CaptureSnapshot().Ships).Velocity;
        session.AdvanceTo(entersAt);

        ship = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(ManeuverPhaseKind.CruiseTravel, ship.Maneuver?.CurrentPhase?.Kind);
        Assert.InRange(ship.Velocity.MillimetersPerSecondX - before.MillimetersPerSecondX, 0, 10);
        ShipCruiseEnteredFact entered = Assert.Single(session.ReadFactsAfter(null, 64).Facts
            .Select(entry => entry.Fact).OfType<ShipCruiseEnteredFact>());
        Assert.Equal(ship.Velocity, entered.Velocity);

        var sampleAt = new SimulationTime(entersAt.Milliseconds + 2_000);
        session.AdvanceTo(sampleAt);
        Assert.True(Assert.Single(session.CaptureSnapshot().Ships).Velocity.MillimetersPerSecondX
            > entered.Velocity.MillimetersPerSecondX);
        var limits = new SaveJsonLimits(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "radial-route");
        CheckpointResult<InertSaveDocument> saved = SaveContentTestFixture.Encode(session, metadata, limits);
        Assert.True(saved.IsSuccess, saved.Failure?.Message);
        CheckpointResult<GameSession> loaded = SaveContentTestFixture.Restore(saved.Value!, limits, session);
        Assert.True(loaded.IsSuccess, loaded.Failure?.Message);
        using GameSession restored = loaded.Value!;

        SimulationTime dropsAt = ship.Maneuver!.NextBoundary!.Timestamp;
        session.AdvanceTo(dropsAt);
        restored.AdvanceTo(dropsAt);
        GameShipSnapshot expected = Assert.Single(session.CaptureSnapshot().Ships);
        GameShipSnapshot actual = Assert.Single(restored.CaptureSnapshot().Ships);
        Assert.Equal(ManeuverPhaseKind.CruiseDropoutBrake, expected.Maneuver?.CurrentPhase?.Kind);
        Assert.Equal(expected.Position, actual.Position);
        Assert.Equal(expected.Velocity, actual.Velocity);

        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);
        GameSessionTestFixture.AdvanceUntilOrderTerminal(restored);
        actual = Assert.Single(restored.CaptureSnapshot().Ships);
        Assert.Equal(ShipOrderStatus.Completed, actual.CurrentOrder?.Status);
        Assert.Equal(GameSessionTestFixture.Position(100_000, 0), actual.Position);
        Assert.Equal(ShipVelocity.Zero, actual.Velocity);
    }
}
