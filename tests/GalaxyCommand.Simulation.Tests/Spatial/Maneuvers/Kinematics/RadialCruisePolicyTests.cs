using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class RadialCruisePolicyTests
{
    private static readonly SimulationDuration Sample = new(50);
    private static readonly RadialDragProfile Drag = new(new(4_000), new(80), new(300_000));

    [Fact]
    public void EntryRequiresNinetyPercentSpeedAndCourseAlignmentWithCurrentNose()
    {
        Assert.Equal(270_000UL, RadialCruisePolicy.EntrySpeed(300_000));
        Assert.Equal(10UL, RadialCruisePolicy.EntrySpeed(11));
        Assert.False(RadialCruisePolicy.MayEngage(State(0, -269_999, 90_000), 300_000));
        Assert.True(RadialCruisePolicy.MayEngage(State(0, -270_000, 93_000), 300_000));
        Assert.False(RadialCruisePolicy.MayEngage(State(0, -270_000, 93_001), 300_000));
        Assert.False(RadialCruisePolicy.MayEngage(State(0, -270_000, 270_000), 300_000));
        Assert.False(RadialCruisePolicy.MayEngage(State(0, 0, 0), 300_000));
    }

    [Theory]
    [InlineData(0, 4_000)]
    [InlineData(1_000, 15_875)]
    [InlineData(2_000, 42_000)]
    [InlineData(4_000, 80_000)]
    [InlineData(50_000, 80_000)]
    public void CruiseThrustUsesTheFourSecondPrototypeEase(ulong elapsed, ulong thrust) =>
        Assert.Equal(thrust, RadialCruisePolicy.ForwardThrust(4_000, new(elapsed)));

    [Fact]
    public void SteeringScalesWithTheWholeVelocityVectorAndNeverAmplifiesOrdinaryTurning()
    {
        var clockwise = new ShipAngularRate(90_000);
        var counterClockwise = new ShipAngularRate(-90_000);
        Assert.Equal(clockwise, RadialCruisePolicy.SteeringRate(clockwise, ShipVelocity.Zero, 300_000));
        Assert.Equal(clockwise, RadialCruisePolicy.SteeringRate(clockwise, new(270_000, 0), 300_000));
        Assert.Equal(new ShipAngularRate(-18_000),
            RadialCruisePolicy.SteeringRate(counterClockwise, new(810_000, 1_080_000), 300_000));
    }

    [Fact]
    public void SteeringCruiseBendsTheCommittedTrajectoryWithoutChangingItsStartOrTargetSpeed()
    {
        var state = State(1_354_584, 0, 0);
        var turn = new ShipAngularRate(90_000);
        AnalyticManeuverSegment steered = RadialCruisePolicy.PlanCruiseInterval(new(0), Sample, state, default, Drag,
            4_000, new SimulationDuration(4_000), turn, 300_000);

        Assert.Equal(state, steered.StateAt(steered.StartsAt));
        (ShipKinematicState middle, PreciseManeuverRemainder middleRemainder) = steered.EvaluatePrecise(new(25));
        Assert.True(middle.Velocity.MillimetersPerSecondY < 0);
        Assert.True(middleRemainder.PositionY < 0);
        ShipKinematicState end = steered.StateAt(steered.EndsAt);
        Assert.InRange(end.Velocity.MillimetersPerSecondY, -22_000, -20_000);
        Assert.InRange(ManeuverVector.SpeedMagnitude(end.Velocity), 1_354_582UL, 1_354_586UL);
        Assert.Equal(end.Heading, ManeuverHeadingProjection.ResolveCourseHeading(end.Velocity.MillimetersPerSecondX,
            end.Velocity.MillimetersPerSecondY));
        Assert.Equal(steered, RadialCruisePolicy.PlanCruiseInterval(new(0), Sample, state, default, Drag,
            4_000, new SimulationDuration(4_000), turn, 300_000));
    }

    [Fact]
    public void UnsteeredDropoutIsIdenticalToOrdinaryCoasting()
    {
        var state = State(270_100, -123, 0);
        var remainder = new PreciseManeuverRemainder(17, -11, 93, -271, 61);
        AnalyticManeuverSegment ordinary = ThrustAndDragMotion.PlanThrustInterval(new(0), Sample, state, remainder, Drag,
            ShipAcceleration.Zero, ShipAngularRate.Zero);
        AnalyticManeuverSegment dropout = RadialCruisePolicy.PlanDropoutInterval(new(0), Sample, state, remainder, Drag,
            ShipAngularRate.Zero, 300_000);

        Assert.Equal(ordinary, dropout);
        Assert.True(ManeuverVector.SpeedMagnitude(dropout.StateAt(dropout.EndsAt).Velocity) < 270_000UL);
    }

    [Theory]
    [InlineData(4_000, 80, 60_000, 58_732)]
    [InlineData(12_000, 240, 110_000, 112_877)]
    public void StraightCruiseRampMatchesThePrototypeDuringTheFirstSecond(ulong thrust, ulong floor, ulong equilibrium,
        long prototypeSpeed)
    {
        var drag = new RadialDragProfile(new(thrust), new(floor), new(equilibrium));
        ShipKinematicState state = State((long)RadialCruisePolicy.EntrySpeed(equilibrium), 0, 0);
        PreciseManeuverRemainder remainder = default;
        for (ulong time = 0; time < 1_000; time += Sample.Milliseconds)
        {
            AnalyticManeuverSegment interval = RadialCruisePolicy.PlanCruiseInterval(new(time), Sample, state, remainder,
                drag, thrust, new SimulationDuration(time), ShipAngularRate.Zero, equilibrium);
            (state, remainder) = interval.EvaluatePrecise(interval.EndsAt);
        }

        Assert.InRange(state.Velocity.MillimetersPerSecondX, prototypeSpeed - 10, prototypeSpeed + 10);
        Assert.Equal(0, state.Velocity.MillimetersPerSecondY);
    }

    private static ShipKinematicState State(long x, long y, uint heading) => new(
        new SystemPosition(new SystemId(1), new SpatialPosition(new SpatialCoordinate(0), new SpatialCoordinate(0))),
        new ShipVelocity(x, y), new ShipHeading(heading));
}
