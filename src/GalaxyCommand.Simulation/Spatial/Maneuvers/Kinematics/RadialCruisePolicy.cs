namespace GalaxyCommand.Simulation;

/// <summary>Shared entry, thrust, steering, and dropout rules for radial-drag cruise.</summary>
internal static class RadialCruisePolicy
{
    internal const ulong RampMilliseconds = 4_000;
    internal const ulong PeakThrustMultiplier = 20;
    private const int CourseToleranceMillidegrees = 3_000;
    private const ulong RampHalfMilliseconds = 2 * RampMilliseconds;

    /// <summary>Returns the first whole speed that reaches ninety percent of ordinary equilibrium.</summary>
    internal static ulong EntrySpeed(ulong ordinaryEquilibrium) =>
        (ulong)(((UInt128)ordinaryEquilibrium * 9 + 9) / 10);

    /// <summary>Admits cruise only when the ship is moving fast enough and along its current nose.</summary>
    internal static bool MayEngage(ShipKinematicState state, ulong ordinaryEquilibrium)
    {
        if (state.Velocity == ShipVelocity.Zero || ordinaryEquilibrium == 0
            || ManeuverVector.SpeedMagnitude(state.Velocity) < EntrySpeed(ordinaryEquilibrium))
            return false;

        ShipHeading course = ManeuverHeadingProjection.ResolveCourseHeading(
            state.Velocity.MillimetersPerSecondX, state.Velocity.MillimetersPerSecondY);
        return Math.Abs(state.Heading.ShortestTurnTo(course)) <= CourseToleranceMillidegrees;
    }

    /// <summary>Eases from ordinary thrust to peak cruise thrust over four simulated seconds.</summary>
    internal static ulong ForwardThrust(ulong ordinaryThrust, SimulationDuration elapsed) =>
        SampleThrust(ordinaryThrust, 2 * Math.Min(elapsed.Milliseconds, RampMilliseconds));

    /// <summary>Scales requested steering by maneuver speed divided by live speed, capped at its ordinary rate.</summary>
    internal static ShipAngularRate SteeringRate(ShipAngularRate ordinaryRate, ShipVelocity velocity, ulong ordinaryEquilibrium)
    {
        if (ordinaryRate == ShipAngularRate.Zero) return ordinaryRate;

        ulong speed = ManeuverVector.SpeedMagnitude(velocity);
        ulong threshold = EntrySpeed(ordinaryEquilibrium);
        return speed <= threshold ? ordinaryRate : new ShipAngularRate(checked((long)ManeuverKinematics.RoundSignedRatio(
            (Int128)ordinaryRate.MillidegreesPerSecond * threshold, speed)));
    }

    /// <summary>Plans cruise propulsion with ordinary radial drag and a continuous steered trajectory.</summary>
    internal static AnalyticManeuverSegment PlanCruiseInterval(SimulationTime now, SimulationDuration duration,
        ShipKinematicState state, PreciseManeuverRemainder remainder, RadialDragProfile drag,
        ulong ordinaryForwardThrust, SimulationDuration cruiseElapsed, ShipAngularRate ordinaryTurn, ulong ordinaryEquilibrium)
    {
        ulong midpoint = 2 * Math.Min(cruiseElapsed.Milliseconds, RampMilliseconds)
            + Math.Min(duration.Milliseconds, RampHalfMilliseconds);
        ulong thrust = SampleThrust(ordinaryForwardThrust, midpoint);
        ShipAngularRate steering = SteeringRate(ordinaryTurn, state.Velocity, ordinaryEquilibrium);
        AnalyticManeuverSegment radial = ThrustAndDragMotion.PlanThrustInterval(now, duration, state, remainder,
            drag, AlongCourse(state, thrust), steering);
        return BendCourse(radial, duration, remainder);
    }

    /// <summary>Plans a drag-only dropout with the same steering law and no velocity reset at maneuver speed.</summary>
    internal static AnalyticManeuverSegment PlanDropoutInterval(SimulationTime now, SimulationDuration duration,
        ShipKinematicState state, PreciseManeuverRemainder remainder, RadialDragProfile drag,
        ShipAngularRate ordinaryTurn, ulong ordinaryEquilibrium)
    {
        ShipAngularRate steering = SteeringRate(ordinaryTurn, state.Velocity, ordinaryEquilibrium);
        AnalyticManeuverSegment radial = ThrustAndDragMotion.PlanThrustInterval(now, duration, state, remainder,
            drag, ShipAcceleration.Zero, steering);
        return BendCourse(radial, duration, remainder);
    }

    /// <summary>Samples smoothstep with exact half-millisecond inputs so odd intervals share the same ramp.</summary>
    private static ulong SampleThrust(ulong ordinaryThrust, ulong halfMilliseconds)
    {
        ulong t = Math.Min(halfMilliseconds, RampHalfMilliseconds);
        ulong rampCubed = RampHalfMilliseconds * RampHalfMilliseconds * RampHalfMilliseconds;
        // Smoothstep is t²(3T - 2t) / T³. Keep its fraction until final fixed-point publication.
        ulong boost = (PeakThrustMultiplier - 1) * t * t * (3 * RampHalfMilliseconds - 2 * t);
        return checked((ulong)(((UInt128)ordinaryThrust * (rampCubed + boost) + rampCubed / 2) / rampCubed));
    }

    /// <summary>Applies cruise thrust along velocity, using the nose only when there is no existing course.</summary>
    private static ShipAcceleration AlongCourse(ShipKinematicState state, ulong thrust)
    {
        if (thrust == 0) return ShipAcceleration.Zero;

        ulong speed = ManeuverVector.SpeedMagnitude(state.Velocity);
        if (speed == 0) return ManeuverHeadingProjection.ProjectForward(state.Heading, new ManeuverAcceleration(thrust));

        return new ShipAcceleration(
            checked((long)ManeuverKinematics.RoundSignedRatio((Int128)state.Velocity.MillimetersPerSecondX * thrust, speed)),
            checked((long)ManeuverKinematics.RoundSignedRatio((Int128)state.Velocity.MillimetersPerSecondY * thrust, speed)));
    }

    /// <summary>Targets the rotated radial-model endpoint while preserving the committed fractional start state.</summary>
    private static AnalyticManeuverSegment BendCourse(AnalyticManeuverSegment radial, SimulationDuration duration,
        PreciseManeuverRemainder startRemainder)
    {
        if (radial.AngularRate == ShipAngularRate.Zero) return radial;

        (ShipKinematicState end, PreciseManeuverRemainder endRemainder) = radial.EvaluatePrecise(radial.EndsAt);
        int turn = radial.Start.Heading.ShortestTurnTo(end.Heading);
        if (turn == 0) return radial;

        long revolution = ShipHeading.MillidegreesPerRevolution;
        var angle = new ShipHeading((uint)((turn + revolution) % revolution));
        (Int128 targetX, Int128 targetY) = ManeuverHeadingProjection.RotateVelocityPrecisely(angle, end.Velocity, endRemainder);
        var acceleration = new ShipAcceleration(
            AccelerationToTarget(radial.Start.Velocity.MillimetersPerSecondX, startRemainder.VelocityX, targetX, duration),
            AccelerationToTarget(radial.Start.Velocity.MillimetersPerSecondY, startRemainder.VelocityY, targetY, duration));
        // One constant-acceleration segment approximates the arc and remains visible to swept-range queries.
        return new AnalyticManeuverSegment(radial.StartsAt, radial.EndsAt, radial.Start, acceleration, radial.AngularRate)
        {
            StartRemainder = startRemainder,
        };
    }

    private static long AccelerationToTarget(long start, long remainder, Int128 target, SimulationDuration duration) =>
        checked((long)ManeuverKinematics.RoundSignedRatio(
            target - ((Int128)start * PreciseManeuverRemainder.RateScale + remainder), duration.Milliseconds));
}
