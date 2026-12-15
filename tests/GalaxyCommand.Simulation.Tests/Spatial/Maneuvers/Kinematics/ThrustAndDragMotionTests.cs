using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class ThrustAndDragMotionTests
{
    private static readonly SimulationDuration Sample = new(50);
    private static readonly RadialDragProfile Drag = new(new ManeuverAcceleration(10_000),
        new ManeuverAcceleration(200), new ManeuverSpeed(100_000));

    [Fact]
    public void IndependentStrafeDoesNotReduceTheRequestedForwardThrust()
    {
        ShipKinematicState atRest = State(0, 0);
        AnalyticManeuverSegment forward = Thrust(atRest, new ShipAcceleration(10_000, 0));
        ShipAcceleration combinedThrust = ManeuverHeadingProjection.ProjectIndependent(ShipHeading.Zero, 10_000, -1_500);
        AnalyticManeuverSegment combined = Thrust(atRest, combinedThrust, turn: new ShipAngularRate(90_000));

        Assert.InRange(combined.StateAt(combined.EndsAt).Velocity.MillimetersPerSecondX,
            forward.StateAt(forward.EndsAt).Velocity.MillimetersPerSecondX - 1,
            forward.StateAt(forward.EndsAt).Velocity.MillimetersPerSecondX + 1);
        Assert.InRange(combined.StateAt(combined.EndsAt).Velocity.MillimetersPerSecondY, 70, 80);
        Assert.Equal(new ShipHeading(4_500), combined.StateAt(combined.EndsAt).Heading);
    }

    [Fact]
    public void StrafeLeavesDragOnUncommandedForwardDrift()
    {
        ShipKinematicState drifting = State(60_000, 0);
        AnalyticManeuverSegment coast = Thrust(drifting, ShipAcceleration.Zero);
        AnalyticManeuverSegment strafe = Thrust(drifting, new ShipAcceleration(0, 1_500));
        long coastForward = coast.StateAt(coast.EndsAt).Velocity.MillimetersPerSecondX;
        ShipVelocity strafeVelocity = strafe.StateAt(strafe.EndsAt).Velocity;

        Assert.True(strafeVelocity.MillimetersPerSecondX < 60_000);
        Assert.InRange(strafeVelocity.MillimetersPerSecondX, coastForward - 1, coastForward + 1);
        Assert.InRange(strafeVelocity.MillimetersPerSecondY, 70, 80);
    }

    [Theory]
    [InlineData(25_000)]
    [InlineData(10_000)]
    public void SteepDragStartsForwardAndSettlesWithoutOscillation(ulong equilibrium)
    {
        var drag = new RadialDragProfile(new(1_000_000), new(20_000), new(equilibrium));
        ShipKinematicState state = State(0, 0);
        PreciseManeuverRemainder remainder = default;
        SimulationTime at = SimulationTime.Zero;

        for (int step = 0; step < 20; step++)
        {
            long before = state.Velocity.MillimetersPerSecondX;
            AnalyticManeuverSegment interval = ThrustAndDragMotion.PlanThrustInterval(at, Sample,
                state, remainder, drag, new ShipAcceleration(1_000_000, 0), ShipAngularRate.Zero);
            (state, remainder) = interval.EvaluatePrecise(interval.EndsAt);
            at = interval.EndsAt;

            Assert.InRange(state.Velocity.MillimetersPerSecondX, Math.Max(1, before), (long)equilibrium);
            Assert.Equal(0, state.Velocity.MillimetersPerSecondY);
        }

        Assert.InRange(state.Velocity.MillimetersPerSecondX, (long)equilibrium - 1, (long)equilibrium);
    }

    [Fact]
    public void AnActiveRadialBrakeSlowsBothAxesFasterThanCoasting()
    {
        ShipKinematicState drifting = State(3_000, -4_000);
        AnalyticManeuverSegment coast = Thrust(drifting, ShipAcceleration.Zero);
        AnalyticManeuverSegment brake = Brake(drifting, 2_000);
        ShipVelocity coastVelocity = coast.StateAt(coast.EndsAt).Velocity;
        ShipVelocity brakeVelocity = brake.StateAt(brake.EndsAt).Velocity;

        Assert.InRange(brakeVelocity.MillimetersPerSecondX, 1, coastVelocity.MillimetersPerSecondX - 1);
        Assert.InRange(brakeVelocity.MillimetersPerSecondY, coastVelocity.MillimetersPerSecondY + 1, -1);
    }

    [Fact]
    public void CoastStillSlowsWhenPositiveDragRoundsBelowOneAccelerationUnit()
    {
        var lowDrag = new RadialDragProfile(new(10), default, new(300_000));
        ShipKinematicState drifting = State(1_000, 0);

        AnalyticManeuverSegment coast = ThrustAndDragMotion.PlanThrustInterval(SimulationTime.Zero, Sample,
            drifting, default, lowDrag, ShipAcceleration.Zero, ShipAngularRate.Zero);

        Assert.Equal(new ShipAcceleration(-1, 0), coast.Acceleration);
        Assert.Equal(-50, coast.EvaluatePrecise(coast.EndsAt).Remainder.VelocityX);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SlowdownCannotReverseFractionalVelocity(bool activeBrake)
    {
        ShipKinematicState drifting = State(1, -1);
        var fraction = new PreciseManeuverRemainder(10, -10, -400, 400, 25);
        AnalyticManeuverSegment interval = activeBrake
            ? Brake(drifting, 2_000, fraction)
            : Thrust(drifting, ShipAcceleration.Zero, fraction);

        Assert.Equal(fraction, interval.StartRemainder);
        for (ulong time = 1; time <= 50; time++)
        {
            (ShipKinematicState state, PreciseManeuverRemainder remainder) = interval.EvaluatePrecise(new SimulationTime(time));
            Assert.True(state.Velocity.MillimetersPerSecondX * PreciseManeuverRemainder.RateScale + remainder.VelocityX >= 0);
            Assert.True(state.Velocity.MillimetersPerSecondY * PreciseManeuverRemainder.RateScale + remainder.VelocityY <= 0);
        }
        Assert.Equal(ShipVelocity.Zero, interval.StateAt(interval.EndsAt).Velocity);
    }

    [Theory]
    [InlineData(4_000, 80, 60_000, 800, 50, 2_215, 11_729)]
    [InlineData(4_000, 80, 60_000, 800, 250, 5_459, 25_667)]
    [InlineData(12_000, 240, 110_000, 2_400, 50, 1_276, 6_776)]
    [InlineData(12_000, 240, 110_000, 2_400, 250, 3_110, 14_860)]
    public void ReplaysPrototypeApproachesWithinTheProductionArrivalTolerance(long thrust, ulong floor,
        ulong stockSpeed, ulong brake, long destination, ulong thrustEndsAt, ulong arrivalTime)
    {
        // The phase times are the independently solved stop-to-stop profiles from the flight experiment.
        var drag = new RadialDragProfile(new((ulong)thrust), new(floor), new(stockSpeed));
        ShipKinematicState state = State(0, 0);
        PreciseManeuverRemainder fraction = default;
        ulong now = 0;
        while (now < arrivalTime)
        {
            bool accelerating = now < thrustEndsAt;
            ulong phaseEnd = accelerating ? thrustEndsAt : arrivalTime;
            var duration = new SimulationDuration(Math.Min(Sample.Milliseconds, phaseEnd - now));
            AnalyticManeuverSegment interval = accelerating
                ? ThrustAndDragMotion.PlanThrustInterval(new(now), duration, state, fraction, drag,
                    new ShipAcceleration(thrust, 0), ShipAngularRate.Zero)
                : ThrustAndDragMotion.PlanBrakeInterval(new(now), duration, state, fraction, drag, brake, ShipAngularRate.Zero);
            (state, fraction) = interval.EvaluatePrecise(interval.EndsAt);
            now = interval.EndsAt.Milliseconds;
        }

        Assert.InRange(state.Position.Position.X.Units, destination - 1, destination + 1);
        Assert.Equal(0, state.Position.Position.Y.Units);
        Assert.InRange(ManeuverVector.SpeedMagnitude(state.Velocity), 0UL, 10UL);
    }

    private static AnalyticManeuverSegment Thrust(ShipKinematicState state, ShipAcceleration thrust,
        PreciseManeuverRemainder fraction = default, ShipAngularRate turn = default) =>
        ThrustAndDragMotion.PlanThrustInterval(SimulationTime.Zero, Sample, state, fraction, Drag, thrust, turn);

    private static AnalyticManeuverSegment Brake(ShipKinematicState state, ulong thrust,
        PreciseManeuverRemainder fraction = default) =>
        ThrustAndDragMotion.PlanBrakeInterval(SimulationTime.Zero, Sample, state, fraction, Drag, thrust, ShipAngularRate.Zero);

    private static ShipKinematicState State(long vx, long vy) => new(
        new SystemPosition(new SystemId(1), new SpatialPosition(new SpatialCoordinate(0), new SpatialCoordinate(0))),
        new ShipVelocity(vx, vy), ShipHeading.Zero);
}
