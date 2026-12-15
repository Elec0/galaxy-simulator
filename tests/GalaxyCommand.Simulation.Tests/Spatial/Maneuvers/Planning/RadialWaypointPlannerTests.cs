namespace GalaxyCommand.Simulation.Tests;

public sealed class RadialWaypointPlannerTests
{
    [Fact]
    public void RoutineRightAngleUsesCruiseAndKeepsTheTurnNearTheWaypoint()
    {
        ShipKinematicState start = new(Position(0, 0), ShipVelocity.Zero, ShipHeading.Zero);
        SystemPosition waypoint = Position(25_000, 0);
        SystemPosition destination = Position(25_000, 25_000);
        EffectiveShipManeuverCapability capability = Stock();
        Assert.True(RadialRoutePlanner.TryPlan(SimulationTime.Zero, start, default, waypoint, null,
            capability, out RadialRoutePlan? direct));

        Assert.True(RadialWaypointPlanner.TryPlan(SimulationTime.Zero, start, default,
            [waypoint, destination], null, capability, out RadialRoutePlan? through, out IReadOnlyList<SimulationTime> times));

        SimulationTime crossing = Assert.Single(times);
        Assert.NotNull(through);
        Assert.NotNull(direct);
        Assert.True(crossing.Milliseconds < direct.EndsAt.Milliseconds + 20_000);
        RadialRoutePhase[] inbound = through.Phases.TakeWhile(phase => phase.Samples[^1].EndsAt <= crossing).ToArray();
        Assert.Contains(inbound, phase => phase.Kind == ManeuverPhaseKind.CruiseTravel);
        ShipKinematicState atWaypoint = inbound[^1].Samples[^1].StateAt(crossing);
        Assert.True(ManeuverArrival.IsFlyThroughWaypointReached(atWaypoint, waypoint));
        Assert.True(atWaypoint.Velocity.MillimetersPerSecondY > 0);
        Assert.Equal(0, atWaypoint.Velocity.MillimetersPerSecondX);
        Assert.All(inbound.SelectMany(phase => phase.Samples), sample =>
        {
            InteractionSweptBounds bounds = InteractionSweptBoundsQuery.Find(InteractionPhaseCurve.From(sample),
                sample.StartsAt, sample.EndsAt)!;
            Assert.InRange(bounds.MinY, -200, 200);
            Assert.InRange(bounds.MaxY, -200, 200);
        });

        AnalyticManeuverSegment beforeCorner = inbound[^2].Samples[^1];
        AnalyticManeuverSegment firstCorner = inbound[^1].Samples[0];
        (ShipKinematicState join, PreciseManeuverRemainder remainder) = beforeCorner.EvaluatePrecise(beforeCorner.EndsAt);
        Assert.Equal(beforeCorner.EndsAt, firstCorner.StartsAt);
        Assert.Equal(join, firstCorner.Start);
        Assert.Equal(remainder, firstCorner.StartRemainder);
        Assert.NotEqual(ShipVelocity.Zero, join.Velocity);
    }

    [Fact]
    public void RoutineReversalRetainsCruiseAndCrossesInTheOutgoingDirection()
    {
        ShipKinematicState start = new(Position(0, 0), ShipVelocity.Zero, ShipHeading.Zero);
        SystemPosition waypoint = Position(25_000, 0);
        SystemPosition destination = Position(1_000, 0);

        Assert.True(RadialWaypointPlanner.TryPlan(SimulationTime.Zero, start, default,
            [waypoint, destination], null, Stock(), out RadialRoutePlan? through, out IReadOnlyList<SimulationTime> times));

        Assert.NotNull(through);
        SimulationTime crossing = Assert.Single(times);
        RadialRoutePhase[] inbound = through.Phases.TakeWhile(phase => phase.Samples[^1].EndsAt <= crossing).ToArray();
        Assert.Contains(inbound, phase => phase.Kind == ManeuverPhaseKind.CruiseTravel);
        Assert.InRange(crossing.Milliseconds, 1UL, 165_000UL);
        ShipKinematicState atWaypoint = inbound[^1].Samples[^1].StateAt(crossing);
        Assert.True(ManeuverArrival.IsFlyThroughWaypointReached(atWaypoint, waypoint));
        Assert.True(atWaypoint.Velocity.MillimetersPerSecondX < 0);
        Assert.Equal(0, atWaypoint.Velocity.MillimetersPerSecondY);
    }

    private static EffectiveShipManeuverCapability Stock() => GameSessionTestFixture.ManeuverCapability.ResolveForMass(
        GameSessionTestFixture.ManeuverCapability.BaseMassKilograms);

    private static SystemPosition Position(long x, long y) => GameSessionTestFixture.Position(x, y);
}
