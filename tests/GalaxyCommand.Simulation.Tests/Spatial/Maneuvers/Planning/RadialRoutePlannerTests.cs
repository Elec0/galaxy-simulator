namespace GalaxyCommand.Simulation.Tests;

public sealed class RadialRoutePlannerTests
{
    [Fact]
    public void LongRouteSelectsCruiseWithContinuousEntryAndExit()
    {
        ShipKinematicState start = new(Position(0, 0), ShipVelocity.Zero, new ShipHeading(0));
        SystemPosition destination = Position(50_000, 0);
        EffectiveShipManeuverCapability capability = BundledShip();

        Assert.True(RadialRoutePlanner.TryPlan(SimulationTime.Zero, start, PreciseManeuverRemainder.Zero,
            destination, null, capability, out RadialRoutePlan? plan));

        Assert.NotNull(plan);
        Assert.DoesNotContain(plan.Phases, phase => phase.Kind == ManeuverPhaseKind.MovingSpool);
        RadialRoutePhase cruise = Assert.Single(plan.Phases, phase => phase.Kind == ManeuverPhaseKind.CruiseTravel);
        RadialRoutePhase dropout = Assert.Single(plan.Phases, phase => phase.Kind == ManeuverPhaseKind.CruiseDropoutBrake);
        RadialFlightCapability radial = RadialFlightCapability.From(capability);
        Assert.True(RadialCruisePolicy.MayEngage(cruise.Samples[0].Start, radial.OrdinaryEquilibrium));
        Assert.Equal(cruise.Samples[^1].StateAt(cruise.Samples[^1].EndsAt), dropout.Samples[0].Start);
        Assert.True(dropout.Samples[0].Acceleration.MillimetersPerSecondSquaredX < 0);
        Assert.Equal(destination, plan.End.Position);
        Assert.Equal(ShipVelocity.Zero, plan.End.Velocity);
    }

    [Theory]
    [InlineData(50, 0, 0, 0)]
    [InlineData(250, -10, 0, 0)]
    [InlineData(30, 40, -10_000, 20_000)]
    public void ShortApproachFinishesAtRestWithoutCruise(long x, long y, long velocityX, long velocityY)
    {
        ShipKinematicState start = new(Position(0, 0), new(velocityX, velocityY), new ShipHeading(0));
        SystemPosition destination = Position(x, y);

        Assert.True(RadialRoutePlanner.TryPlan(SimulationTime.Zero, start, PreciseManeuverRemainder.Zero,
            destination, new ShipHeading(45_000), BundledShip(), out RadialRoutePlan? plan));

        Assert.NotNull(plan);
        Assert.DoesNotContain(plan.Phases, phase => phase.Kind == ManeuverPhaseKind.CruiseTravel);
        Assert.Contains(plan.Phases, phase => phase.Kind == ManeuverPhaseKind.ActiveBrake);
        Assert.Equal(destination, plan.End.Position);
        Assert.Equal(ShipVelocity.Zero, plan.End.Velocity);
        Assert.Equal(new ShipHeading(45_000), plan.End.Heading);
        (ShipKinematicState state, PreciseManeuverRemainder remainder) = (start, PreciseManeuverRemainder.Zero);
        foreach (AnalyticManeuverSegment sample in plan.Phases.SelectMany(phase => phase.Samples))
        {
            Assert.Equal(state, sample.Start);
            Assert.Equal(remainder, sample.StartRemainder);
            (state, remainder) = sample.EvaluatePrecise(sample.EndsAt);
        }
    }

    [Fact]
    public void SystemScaleCruiseUsesAnAnalyticHoldAndCorrectsOffAxisRounding()
    {
        ShipKinematicState start = new(Position(0, 0), ShipVelocity.Zero, new ShipHeading(0));
        SystemPosition destination = Position(800_000, 600_000);

        Assert.True(RadialRoutePlanner.TryPlan(SimulationTime.Zero, start, PreciseManeuverRemainder.Zero,
            destination, null, BundledShip(), out RadialRoutePlan? plan));

        Assert.NotNull(plan);
        RadialRoutePhase cruise = Assert.Single(plan.Phases, phase => phase.Kind == ManeuverPhaseKind.CruiseTravel);
        AnalyticManeuverSegment hold = Assert.Single(cruise.Samples,
            sample => sample.EndsAt.Milliseconds - sample.StartsAt.Milliseconds > 60_000);
        Assert.Equal(ShipAcceleration.Zero, hold.Acceleration);
        Assert.Equal(destination, plan.End.Position);
        Assert.Equal(ShipVelocity.Zero, plan.End.Velocity);
    }

    [Fact]
    public void MovingReplanBeginsTurningWhileBrakingTheOriginalDrift()
    {
        ShipKinematicState start = new(Position(0, 0), new(30_000, 0), new ShipHeading(0));

        Assert.True(RadialRoutePlanner.TryPlan(SimulationTime.Zero, start, PreciseManeuverRemainder.Zero,
            Position(0, -100), null, BundledShip(), out RadialRoutePlan? plan));

        Assert.NotNull(plan);
        RadialRoutePhase braking = plan.Phases[0];
        Assert.Equal(ManeuverPhaseKind.ActiveBrake, braking.Kind);
        AnalyticManeuverSegment first = braking.Samples[0];
        Assert.True(first.AngularRate.MillidegreesPerSecond > 0);
        Assert.True(first.Acceleration.MillimetersPerSecondSquaredX < 0);
        Assert.Equal(0, first.Acceleration.MillimetersPerSecondSquaredY);
    }

    [Fact]
    public void ExtremeEngineCanThrottleDownForARepresentableShortApproach()
    {
        ShipKinematicState start = new(Position(0, 0), ShipVelocity.Zero, new ShipHeading(0));
        SystemPosition destination = Position(2, 0);
        EffectiveShipManeuverCapability capability = new ShipManeuverCapability(10_000,
            new(1_000_000_000_000), null, new(30_000), new(1_000_000), new(45_000), new(10_000)).ResolveForMass(10_000);

        Assert.True(RadialRoutePlanner.TryPlan(SimulationTime.Zero, start, PreciseManeuverRemainder.Zero,
            destination, new ShipHeading(90_000), capability, out RadialRoutePlan? plan));

        Assert.NotNull(plan);
        Assert.Equal(destination, plan.End.Position);
        Assert.Equal(ShipVelocity.Zero, plan.End.Velocity);
        Assert.Equal(new ShipHeading(90_000), plan.End.Heading);
    }

    private static EffectiveShipManeuverCapability BundledShip() =>
        new ShipManeuverCapability(10_000, new(10_000), null, new(300_000), new(1_000_000),
            new(45_000), new(10_000)).ResolveForMass(10_000);

    private static SystemPosition Position(long x, long y) => new(new SystemId(1), new(new(x), new(y)));
}
