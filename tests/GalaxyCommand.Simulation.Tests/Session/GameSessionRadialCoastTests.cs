using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class GameSessionRadialCoastTests
{
    [Fact]
    public void CancellingAnOrderUsesTheLowSpeedPartOfTheRadialDragCurve()
    {
        using GameSession session = CreateMovingSession(new SimulationTime(1_000));
        ulong initialSpeed = Speed(session);

        Issue(session, new CancelShipOrderCommand(GameSessionTestFixture.Ship, new ShipOrderId(1)));
        session.AdvanceTo(new SimulationTime(2_000));

        // At this speed the default hull loses a little over 0.2 m/s per second.
        Assert.InRange(initialSpeed - Speed(session), 195ul, 225ul);
    }

    [Fact]
    public void CancelledAutopilotAndNeutralManualFlightCoastFromTheSameState()
    {
        using GameSession cancelled = CreateMovingSession(new SimulationTime(10_000));
        using GameSession manual = CreateMovingSession(new SimulationTime(10_000));
        Issue(cancelled, new CancelShipOrderCommand(GameSessionTestFixture.Ship, new ShipOrderId(1)));
        Issue(manual, new TakeManualFlightControlCommand(GameSessionTestFixture.Ship));

        foreach (var sample in new SimulationTime[] { new(11_025), new(70_000), new(70_025), new(71_050) })
        {
            cancelled.AdvanceTo(sample);
            manual.AdvanceTo(sample);
            GameShipSnapshot actual = Assert.Single(cancelled.CaptureSnapshot().Ships);
            GameShipSnapshot reference = Assert.Single(manual.CaptureSnapshot().Ships);
            Assert.Equal(reference.Position, actual.Position);
            Assert.Equal(reference.Velocity, actual.Velocity);
            Assert.Equal(reference.Heading, actual.Heading);
        }
    }

    [Fact]
    public void EncodedCoastRestoresAndContinuesAcrossTheProjectionBoundary()
    {
        using GameSession uninterrupted = CreateMovingSession(new SimulationTime(10_000));
        Issue(uninterrupted, new CancelShipOrderCommand(GameSessionTestFixture.Ship, new ShipOrderId(1)));
        uninterrupted.AdvanceTo(new SimulationTime(69_975));
        var limits = new SaveJsonLimits(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.NewGuid(), DateTimeOffset.UnixEpoch, "radial-coast");

        CheckpointResult<InertSaveDocument> saved = SaveContentTestFixture.Encode(uninterrupted, metadata, limits);
        Assert.True(saved.IsSuccess, saved.Failure?.Message);
        CheckpointResult<GameSession> loaded = SaveContentTestFixture.Restore(saved.Value!, limits, uninterrupted);
        Assert.True(loaded.IsSuccess, loaded.Failure?.Message);
        using GameSession restored = loaded.Value!;

        foreach (var time in new SimulationTime[] { new(70_000), new(70_025), new(135_025) })
        {
            uninterrupted.AdvanceTo(time);
            restored.AdvanceTo(time);
            GameShipSnapshot expected = Assert.Single(uninterrupted.CaptureSnapshot().Ships);
            GameShipSnapshot actual = Assert.Single(restored.CaptureSnapshot().Ships);
            Assert.Equal(BoundedTerminalPlanKind.PassiveDrag, actual.Maneuver?.PlanKind);
            Assert.Equal(expected.Position, actual.Position);
            Assert.Equal(expected.Velocity, actual.Velocity);
            Assert.Equal(expected.Maneuver?.NextBoundary, actual.Maneuver?.NextBoundary);
        }
    }

    [Fact]
    public void TakingAndReleasingManualControlPreservesFractionalCoastAtSampleBoundaries()
    {
        using GameSession uninterrupted = CreateMovingSession(new SimulationTime(10_000));
        using GameSession switched = CreateMovingSession(new SimulationTime(10_000));
        Issue(uninterrupted, new CancelShipOrderCommand(GameSessionTestFixture.Ship, new ShipOrderId(1)));
        Issue(switched, new CancelShipOrderCommand(GameSessionTestFixture.Ship, new ShipOrderId(1)));
        switched.AdvanceTo(new SimulationTime(11_050));
        Issue(switched, new TakeManualFlightControlCommand(GameSessionTestFixture.Ship));

        for (ulong time = 11_100; time <= 16_000; time += 50)
        {
            uninterrupted.AdvanceTo(new SimulationTime(time));
            switched.AdvanceTo(new SimulationTime(time));
            GameShipSnapshot expected = Assert.Single(uninterrupted.CaptureSnapshot().Ships);
            GameShipSnapshot actual = Assert.Single(switched.CaptureSnapshot().Ships);
            Assert.Equal(expected.Position, actual.Position);
            Assert.Equal(expected.Velocity, actual.Velocity);

            if (time == 12_850)
                Issue(switched, new ReleaseManualFlightControlCommand(GameSessionTestFixture.Ship));
        }
    }

    private static GameSession CreateMovingSession(SimulationTime at)
    {
        GameSession session = GameSessionTestFixture.Create(navigation:
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(100)));
        Issue(session, new MoveShipCommand(GameSessionTestFixture.Ship,
            GameSessionTestFixture.Destination(5_000, 0), OrderPlacement.ReplaceAll));
        session.AdvanceTo(at);
        return session;
    }

    private static ulong Speed(GameSession session) =>
        ManeuverVector.SpeedMagnitude(Assert.Single(session.CaptureSnapshot().Ships).Velocity);

    private static void Issue(GameSession session, GameplayCommand command)
    {
        CommandResult result = session.SubmitCommand(GameSessionTestFixture.Player, command).Result;
        Assert.Equal(CommandResultStatus.Accepted, result.Status);
    }
}
