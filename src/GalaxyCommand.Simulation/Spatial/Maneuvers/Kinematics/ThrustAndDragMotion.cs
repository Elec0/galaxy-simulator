namespace GalaxyCommand.Simulation;

/// <summary>
/// Plans bounded fixed-point intervals under world-space thrust and radial drag.
/// The selected acceleration is constant within the interval so movement and
/// swept-range queries can evaluate the same committed curve.
/// </summary>
internal static class ThrustAndDragMotion
{
    private const ulong MaximumIntervalMilliseconds = 50;

    /// <summary>Samples drag at the estimated midpoint while retaining fractional start state.</summary>
    internal static AnalyticManeuverSegment PlanThrustInterval(SimulationTime now, SimulationDuration duration,
        ShipKinematicState state, PreciseManeuverRemainder remainder, RadialDragProfile profile,
        ShipAcceleration worldThrust, ShipAngularRate turn)
    {
        ValidateDuration(duration);
        if (worldThrust == ShipAcceleration.Zero)
            return PlanRadialSlowdown(now, duration, state, remainder, profile, 0, turn);

        ulong speed = ManeuverVector.SpeedMagnitude(state.Velocity);
        if (profile.RequiresImplicitStep(speed, duration.Milliseconds))
            return ImplicitThrustInterval(now, duration, state, remainder, profile, worldThrust, turn);

        ShipAcceleration initial = profile.NetAccelerationAtSpeed(state.Velocity, worldThrust, speed);
        var midpoint = new ShipVelocity(
            MidpointVelocity(state.Velocity.MillimetersPerSecondX, remainder.VelocityX,
                initial.MillimetersPerSecondSquaredX, duration.Milliseconds),
            MidpointVelocity(state.Velocity.MillimetersPerSecondY, remainder.VelocityY,
                initial.MillimetersPerSecondSquaredY, duration.Milliseconds));
        ulong midpointSpeed = ManeuverVector.SpeedMagnitude(midpoint);
        if (profile.RequiresImplicitStep(midpointSpeed, duration.Milliseconds))
            return ImplicitThrustInterval(now, duration, state, remainder, profile, worldThrust, turn);

        return Interval(now, duration, state, remainder, profile.NetAccelerationAtSpeed(midpoint, worldThrust, midpointSpeed), turn);
    }

    /// <summary>Uses backward Euler on steep drag so thrust cannot stall or propel a ship backwards from rest.</summary>
    private static AnalyticManeuverSegment ImplicitThrustInterval(SimulationTime now, SimulationDuration duration,
        ShipKinematicState state, PreciseManeuverRemainder remainder, RadialDragProfile profile,
        ShipAcceleration thrust, ShipAngularRate turn)
    {
        const ulong RateScale = PreciseManeuverRemainder.RateScale;
        Int128 x = (Int128)state.Velocity.MillimetersPerSecondX * RateScale + remainder.VelocityX;
        Int128 y = (Int128)state.Velocity.MillimetersPerSecondY * RateScale + remainder.VelocityY;
        long freeX = checked((long)ManeuverKinematics.RoundSignedRatio(
            x + (Int128)thrust.MillimetersPerSecondSquaredX * duration.Milliseconds, RateScale));
        long freeY = checked((long)ManeuverKinematics.RoundSignedRatio(
            y + (Int128)thrust.MillimetersPerSecondSquaredY * duration.Milliseconds, RateScale));
        ulong freeSpeed = ManeuverVector.SpeedMagnitude(new ShipVelocity(freeX, freeY));

        // In the implicit update the final velocity and its drag point along the free velocity.
        // The remaining equation is monotone in speed, including the jump from zero to the drag floor.
        ulong low = 0;
        ulong high = freeSpeed;
        UInt128 free = (UInt128)freeSpeed * RateScale;
        while (low < high)
        {
            ulong width = high - low;
            ulong middle = low + width / 2 + width % 2;
            UInt128 required = (UInt128)middle * RateScale + (UInt128)profile.DragRateAt(middle) * duration.Milliseconds;
            if (required <= free) low = middle;
            else high = middle - 1;
        }

        var acceleration = new ShipAcceleration(
            ImplicitComponent(x, freeX, freeSpeed, low, duration.Milliseconds),
            ImplicitComponent(y, freeY, freeSpeed, low, duration.Milliseconds));
        return Interval(now, duration, state, remainder, acceleration, turn);
    }

    /// <summary>Projects the implicit endpoint without overflowing at the signed velocity bounds.</summary>
    private static long ImplicitComponent(Int128 start, long freeComponent, ulong freeSpeed, ulong speed, ulong milliseconds)
    {
        if (freeSpeed == 0) return checked((long)ManeuverKinematics.RoundSignedRatio(-start, milliseconds));

        Int128 projection = (Int128)freeComponent * speed;
        Int128 target = (projection / freeSpeed) * PreciseManeuverRemainder.RateScale
            + ManeuverKinematics.RoundSignedRatio((projection % freeSpeed) * PreciseManeuverRemainder.RateScale, freeSpeed);
        return checked((long)ManeuverKinematics.RoundSignedRatio(target - start, milliseconds));
    }

    /// <summary>Adds braking thrust along the velocity vector without allowing the segment to reverse it.</summary>
    internal static AnalyticManeuverSegment PlanBrakeInterval(SimulationTime now, SimulationDuration duration,
        ShipKinematicState state, PreciseManeuverRemainder remainder, RadialDragProfile profile,
        ulong brakeThrust, ShipAngularRate turn)
    {
        ValidateDuration(duration);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(brakeThrust, (ulong)long.MaxValue);
        return PlanRadialSlowdown(now, duration, state, remainder, profile, brakeThrust, turn);
    }

    /// <summary>
    /// Commits a tracked net acceleration only if the thrusters can supply it while compensating drag
    /// throughout the interval. A bound independent of heading also admits simultaneous turning.
    /// </summary>
    internal static bool CanTrackAcceleration(AnalyticManeuverSegment segment, RadialDragProfile profile,
        ulong availableInEveryDirection)
    {
        ulong speed = Math.Max(ManeuverVector.SpeedMagnitude(segment.Start.Velocity),
            ManeuverVector.SpeedMagnitude(segment.StateAt(segment.EndsAt).Velocity));
        var acceleration = new ShipVelocity(segment.Acceleration.MillimetersPerSecondSquaredX,
            segment.Acceleration.MillimetersPerSecondSquaredY);
        // Velocity is affine, so its norm peaks at an endpoint. Allow for the rounded components
        // in both the speed bound and the force projection.
        ulong drag = profile.DragRateAt(checked(speed + 2));
        return (UInt128)ManeuverVector.SpeedMagnitude(acceleration) + drag + 2 <= availableInEveryDirection;
    }

    /// <summary>Caps opposing acceleration against each exact component so fractional drift cannot reverse.</summary>
    private static AnalyticManeuverSegment PlanRadialSlowdown(SimulationTime now, SimulationDuration duration,
        ShipKinematicState state, PreciseManeuverRemainder remainder, RadialDragProfile profile,
        ulong brakeThrust, ShipAngularRate turn)
    {
        ulong speed = ManeuverVector.SpeedMagnitude(state.Velocity);
        if (speed == 0)
        {
            // Settled published velocities must not carry fractional drift into later intervals.
            var settled = new PreciseManeuverRemainder(remainder.PositionX, remainder.PositionY, 0, 0, remainder.Heading);
            return Interval(now, duration, state, settled, ShipAcceleration.Zero, turn);
        }

        ShipAcceleration acceleration = MovingSlowdownAcceleration(state.Velocity, remainder, speed,
            profile, brakeThrust, duration);
        return Interval(now, duration, state, remainder, acceleration, turn);
    }

    /// <summary>Resolves the net opposing rate when the caller already has the velocity's nonzero speed.</summary>
    internal static ShipAcceleration MovingSlowdownAcceleration(ShipVelocity velocity, PreciseManeuverRemainder remainder,
        ulong speed, RadialDragProfile profile, ulong brakeThrust, SimulationDuration duration)
    {
        ulong initialDrag = profile.DragRateAt(speed);
        ulong coastMidpoint = MidpointSpeed(speed, initialDrag, duration.Milliseconds);
        // Preserve progress when a positive physical coast rate falls below one published unit.
        ulong slowdown = Math.Max(1UL, profile.DragRateAt(coastMidpoint));
        if (brakeThrust != 0)
        {
            ulong brakeMidpoint = MidpointSpeed(speed, initialDrag + brakeThrust, duration.Milliseconds);
            // A lower drag sample during a strong brake must not make it slower than coasting.
            slowdown = Math.Max(slowdown, profile.DragRateAt(brakeMidpoint) + brakeThrust);
        }

        return new ShipAcceleration(
            BrakeComponent(velocity.MillimetersPerSecondX, remainder.VelocityX, speed, slowdown, duration.Milliseconds),
            BrakeComponent(velocity.MillimetersPerSecondY, remainder.VelocityY, speed, slowdown, duration.Milliseconds));
    }

    /// <summary>Keeps the moving drag floor when a sample's estimated midpoint has already reached rest.</summary>
    private static ulong MidpointSpeed(ulong speed, ulong slowdown, ulong milliseconds)
    {
        UInt128 reduction = (UInt128)slowdown * milliseconds / (2 * PreciseManeuverRemainder.RateScale);
        return reduction >= speed ? 1 : speed - (ulong)reduction;
    }

    private static long MidpointVelocity(long velocity, long remainder, long acceleration, ulong milliseconds) =>
        checked((long)ManeuverKinematics.RoundSignedRatio(
            2 * ((Int128)velocity * PreciseManeuverRemainder.RateScale + remainder) + (Int128)acceleration * milliseconds,
            2 * PreciseManeuverRemainder.RateScale));

    private static long BrakeComponent(long velocity, long remainder, ulong speed, ulong slowdown, ulong milliseconds)
    {
        Int128 desired = ManeuverKinematics.RoundSignedRatio(-(Int128)velocity * slowdown, speed);
        Int128 stopLimit = -((Int128)velocity * PreciseManeuverRemainder.RateScale + remainder) / milliseconds;
        return checked((long)Int128.Clamp(desired, Int128.Min(0, stopLimit), Int128.Max(0, stopLimit)));
    }

    private static AnalyticManeuverSegment Interval(SimulationTime now, SimulationDuration duration,
        ShipKinematicState state, PreciseManeuverRemainder remainder, ShipAcceleration acceleration, ShipAngularRate turn) =>
        new(now, now.Add(duration), state, acceleration, turn) { StartRemainder = remainder };

    private static void ValidateDuration(SimulationDuration duration)
    {
        if (duration.Milliseconds is 0 or > MaximumIntervalMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(duration), "Thrust samples must be between 1 and 50 milliseconds.");
    }
}
