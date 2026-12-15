using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class ManualFlightMotionTests
{
    private static readonly EffectiveShipManeuverCapability Capability = new ShipManeuverCapability(
        100, new ManeuverAcceleration(10_000), null, new ManeuverSpeed(20_000), new ManeuverSpeed(100_000),
        new ManeuverTurnRate(90_000), new SimulationDuration(1_000)).ResolveForMass(100);

    [Fact]
    public void TurningAndForwardThrustCanBeAppliedTogether()
    {
        AnalyticManeuverSegment interval = Plan(State(0, 0), ManualFlightInput.Forward | ManualFlightInput.TurnRight);

        Assert.Equal(new ShipAngularRate(90_000), interval.AngularRate);
        Assert.InRange(interval.Acceleration.MillimetersPerSecondSquaredX, 9_500, 10_000);
        Assert.True(interval.Acceleration.MillimetersPerSecondSquaredY < 0);
    }

    [Fact]
    public void ReverseAndRightStrafeUseIndependentThrust()
    {
        AnalyticManeuverSegment interval = Plan(State(0, 0), ManualFlightInput.ReverseOrBrake | ManualFlightInput.StrafeRight);

        Assert.InRange(interval.Acceleration.MillimetersPerSecondSquaredX, -2_000, -1_800);
        Assert.InRange(interval.Acceleration.MillimetersPerSecondSquaredY, -1_500, -1_300);
    }

    [Fact]
    public void FullStopBrakesSidewaysVelocityWithoutReversingIt()
    {
        AnalyticManeuverSegment interval = Plan(State(0, -10), ManualFlightInput.FullStop, target: 0, brake: true);

        Assert.Equal(ShipVelocity.Zero, interval.StateAt(interval.EndsAt).Velocity);
        Assert.Equal(ShipAcceleration.Zero, Plan(State(0, 0), ManualFlightInput.FullStop, target: 0, brake: true).Acceleration);
    }

    [Fact]
    public void ThrottleReducesForwardSpeedWhileRadialDragContinuesToSlowSidewaysDrift()
    {
        AnalyticManeuverSegment interval = Plan(State(10_000, -4_000), ManualFlightInput.None, target: 5_000);
        AnalyticManeuverSegment coast = Plan(State(10_000, -4_000), ManualFlightInput.None);
        ShipVelocity velocity = interval.StateAt(interval.EndsAt).Velocity;
        ShipVelocity coasting = coast.StateAt(coast.EndsAt).Velocity;

        Assert.InRange(velocity.MillimetersPerSecondX, 5_000, coasting.MillimetersPerSecondX - 1);
        Assert.True(velocity.MillimetersPerSecondY > -4_000);
        Assert.InRange(velocity.MillimetersPerSecondY, coasting.MillimetersPerSecondY - 1, coasting.MillimetersPerSecondY + 1);
    }

    [Fact]
    public void CoastingAcrossShortIntervalsRetainsSubMeterTravel()
    {
        ShipKinematicState state = State(1_000, 0);
        AnalyticManeuverSegment interval = Plan(state, ManualFlightInput.None, target: 1_000);
        for (int i = 0; i < 25; i++)
        {
            state = interval.StateAt(interval.EndsAt);
            interval = ManualFlightMotion.PlanInterval(interval.EndsAt, state, Capability, ManualFlightInput.None,
                1_000, brake: false, interval);
        }

        long elapsed = (long)interval.StartsAt.Milliseconds;
        long roundedMeters = (elapsed + 500) / 1_000;
        Assert.True(roundedMeters > 0);
        Assert.Equal(roundedMeters, state.Position.Position.X.Units);
    }

    [Fact]
    public void ExactContactAtAManualRenewalUsesThePreservedFraction()
    {
        ShipKinematicState state = State(1_000, 0) with { Position = Position(1) };
        var interval = new AnalyticManeuverSegment(SimulationTime.Zero, new SimulationTime(50), state,
            ShipAcceleration.Zero, ShipAngularRate.Zero)
        {
            StartRemainder = new PreciseManeuverRemainder(-600_000_000, 0, 0, 0, 0),
        };

        Assert.Null(ManeuverSweptRangeQuery.FindFirstContact(interval, Position(2), interval.StartsAt, interval.EndsAt, 1));
    }

    [Fact]
    public void ReleasingTurnAtAHalfUnitDoesNotOscillateAcrossHeadingWrap()
    {
        var turn = new AnalyticManeuverSegment(SimulationTime.Zero, new SimulationTime(500), State(0, 0),
            ShipAcceleration.Zero, new ShipAngularRate(-1)) { StartRemainder = PreciseManeuverRemainder.Zero };
        ShipKinematicState released = turn.StateAt(turn.EndsAt);
        AnalyticManeuverSegment held = ManualFlightMotion.PlanInterval(turn.EndsAt, released, Capability,
            ManualFlightInput.None, null, brake: false, turn);

        Assert.Equal(released.Heading, held.StateAt(held.EndsAt).Heading);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void CoordinateEnvelopeAllowsTheLastIntegralBoundaryPosition(int direction)
    {
        const long edge = 1L << 50;
        ShipKinematicState state = State(direction * 100_000, 0) with { Position = Position(direction * (edge - 1)) };
        var interval = new AnalyticManeuverSegment(new SimulationTime(120), new SimulationTime(170), state,
            ShipAcceleration.Zero, ShipAngularRate.Zero) { StartRemainder = PreciseManeuverRemainder.Zero };

        Assert.Equal(new SimulationTime(130), ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(interval));
    }

    [Fact]
    public void CoordinateEnvelopeAllowsRemainingExactlyAtTheLimit()
    {
        ShipKinematicState state = State(0, 0) with { Position = Position(1L << 50) };

        Assert.Null(ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(Plan(state, ManualFlightInput.None)));
    }

    [Fact]
    public void CoordinateEnvelopeFindsAnExcursionBetweenWholeMilliseconds()
    {
        ShipKinematicState state = State(1_000, 0) with { Position = Position(1L << 50) };
        var interval = new AnalyticManeuverSegment(SimulationTime.Zero, new SimulationTime(50), state,
            new ShipAcceleration(-4_000_000, 0), ShipAngularRate.Zero)
        {
            StartRemainder = new PreciseManeuverRemainder(-1, 0, 0, 0, 0),
        };

        Assert.Equal(SimulationTime.Zero, ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(interval));
    }

    private static AnalyticManeuverSegment Plan(ShipKinematicState state, ManualFlightInput input, long? target = null,
        bool brake = false) => ManualFlightMotion.PlanInterval(SimulationTime.Zero, state, Capability, input, target, brake);

    private static ShipKinematicState State(long xVelocity, long yVelocity) => new(
        Position(0), new ShipVelocity(xVelocity, yVelocity), ShipHeading.Zero);

    private static SystemPosition Position(long x) => new(new SystemId(1),
        new SpatialPosition(new SpatialCoordinate(x), new SpatialCoordinate(0)));
}
