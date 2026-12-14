namespace GalaxyCommand.Simulation;

/// <summary>Held manual-flight actions sampled at a simulation boundary.</summary>
[Flags]
public enum ManualFlightInput
{
    None = 0,
    Forward = 1 << 0,
    ReverseOrBrake = 1 << 1,
    TurnLeft = 1 << 2,
    TurnRight = 1 << 3,
    StrafeLeft = 1 << 4,
    StrafeRight = 1 << 5,
    FullStop = 1 << 6,
}

/// <summary>Interprets forward and reverse keys as thrust controls or adjustments to a persistent speed.</summary>
public enum ManualFlightMode
{
    Momentary,
    Throttle,
}

internal static class ManualFlightMotion
{
    private const int FullScale = 1_000;
    private const long CoordinateLimit = 1L << 50;
    internal static SimulationDuration SampleDuration { get; } = new(50);

    /// <summary>
    /// Returns the last integral timestamp before the first exact coordinate-envelope exit, or null for a safe
    /// interval. The interval must start within the inclusive envelope. No position is clamped or materialized.
    /// </summary>
    internal static SimulationTime? FindLastValidTimeBeforeEnvelopeExit(AnalyticManeuverSegment interval)
    {
        ulong duration = interval.EndsAt.Milliseconds - interval.StartsAt.Milliseconds;
        if (duration <= SampleDuration.Milliseconds && HasRoomForWholeInterval(interval, duration)) return null;

        InteractionPhaseCurve curve = InteractionPhaseCurve.From(interval);
        if (!IsWithinEnvelope(curve, interval.StartsAt))
            throw new ArgumentOutOfRangeException(nameof(interval), "Manual flight must start within the system coordinate envelope.");
        if (IsWithinEnvelope(curve, interval.EndsAt)) return null;

        // Search closed prefixes so a brief excursion cannot disappear between two integral snapshots.
        ulong safe = interval.StartsAt.Milliseconds;
        ulong unsafeTime = interval.EndsAt.Milliseconds;
        while (unsafeTime - safe > 1)
        {
            ulong middle = safe + (unsafeTime - safe) / 2;
            if (IsWithinEnvelope(curve, new SimulationTime(middle))) safe = middle;
            else unsafeTime = middle;
        }
        return new SimulationTime(safe);
    }

    /// <summary>Proves ordinary samples safe without allocating a curve or computing its extrema near any edge.</summary>
    private static bool HasRoomForWholeInterval(AnalyticManeuverSegment interval, ulong duration)
    {
        ShipKinematicState state = interval.Start;
        PreciseManeuverRemainder fraction = interval.StartRemainder ?? PreciseManeuverRemainder.Zero;
        return AxisHasRoom(state.Position.Position.X.Units, fraction.PositionX, state.Velocity.MillimetersPerSecondX,
                fraction.VelocityX, interval.Acceleration.MillimetersPerSecondSquaredX, duration)
            && AxisHasRoom(state.Position.Position.Y.Units, fraction.PositionY, state.Velocity.MillimetersPerSecondY,
                fraction.VelocityY, interval.Acceleration.MillimetersPerSecondSquaredY, duration);
    }

    private static bool AxisHasRoom(long position, long positionRemainder, long velocity, long velocityRemainder,
        long acceleration, Int128 elapsed)
    {
        Int128 exactPosition = (Int128)position * PreciseManeuverRemainder.PositionScale + positionRemainder;
        Int128 exactRate = (Int128)velocity * PreciseManeuverRemainder.RateScale + velocityRemainder;
        Int128 maximumTravel = (Int128.Abs(exactRate) * 2 + Int128.Abs(acceleration) * elapsed) * elapsed;
        return Int128.Abs(exactPosition) + maximumTravel <= (Int128)CoordinateLimit * PreciseManeuverRemainder.PositionScale;
    }

    /// <summary>Checks exact extrema with outward rounding against the whole-meter coordinate limits.</summary>
    private static bool IsWithinEnvelope(InteractionPhaseCurve curve, SimulationTime through)
    {
        InteractionSweptBounds bounds = InteractionSweptBoundsQuery.Find(curve, curve.StartsAt, through)!;
        return bounds.MinX >= -CoordinateLimit && bounds.MaxX <= CoordinateLimit
            && bounds.MinY >= -CoordinateLimit && bounds.MaxY <= CoordinateLimit;
    }

    /// <summary>Evaluates one deterministic interval against the ship's motion and thrust budget.</summary>
    internal static AnalyticManeuverSegment PlanInterval(SimulationTime now, ShipKinematicState state,
        EffectiveShipManeuverCapability capability, ManualFlightInput input, long? targetForwardVelocity, bool brake,
        AnalyticManeuverSegment? previous = null)
    {
        PreciseManeuverRemainder remainder = previous?.EvaluatePrecise(now).Remainder ?? PreciseManeuverRemainder.Zero;
        long maximum = checked((long)capability.MaximumSubCruiseSpeed.MillimetersPerSecond);
        ulong speed = ManeuverVector.SpeedMagnitude(state.Velocity);
        int turning = Axis(input, ManualFlightInput.TurnRight, ManualFlightInput.TurnLeft);
        var angularRate = new ShipAngularRate(checked(turning * (long)capability.TurnRate.MillidegreesPerSecond));
        ShipAcceleration acceleration;
        if (brake || speed > (ulong)maximum)
        {
            // Entering manual flight above the sub-cruise limit uses the same
            // initial braking rate as an unplanned cruise dropout.
            long floor = speed > (ulong)maximum && !brake ? maximum : 0;
            ulong rate = speed > (ulong)maximum
                ? checked(2 * capability.PrimaryAcceleration.MillimetersPerSecondSquared)
                : capability.PrecisionAcceleration.MillimetersPerSecondSquared;
            acceleration = BrakeVector(state.Velocity, speed, floor, rate);
            if (speed == 0) remainder = ClearVelocity(remainder);
        }
        else
        {
            acceleration = ResolveThrust(state, capability, input, targetForwardVelocity);
            if (acceleration == ShipAcceleration.Zero && targetForwardVelocity is null)
            {
                acceleration = BrakeVector(state.Velocity, speed, 0, capability.PassiveDeceleration.MillimetersPerSecondSquared);
                if (speed == 0) remainder = ClearVelocity(remainder);
            }
            acceleration = LimitSpeed(state.Velocity, remainder, acceleration, (ulong)maximum);
        }

        return new AnalyticManeuverSegment(now, now.Add(SampleDuration), state, acceleration, angularRate)
        {
            StartRemainder = remainder,
        };
    }

    internal static long ForwardVelocity(ShipKinematicState state) => ManeuverHeadingProjection.ForwardVelocity(state.Heading, state.Velocity);

    internal static long ClampTargetForwardVelocity(long target, EffectiveShipManeuverCapability capability)
    {
        long maximum = checked((long)capability.MaximumSubCruiseSpeed.MillimetersPerSecond);
        return Math.Clamp(target, -maximum, maximum);
    }

    /// <summary>Spends the available ship-relative thrust while respecting one budget for combined maneuver inputs.</summary>
    private static ShipAcceleration ResolveThrust(ShipKinematicState state, EffectiveShipManeuverCapability capability,
        ManualFlightInput input, long? targetForwardVelocity)
    {
        long primary = checked((long)capability.PrimaryAcceleration.MillimetersPerSecondSquared);
        long precision = checked((long)capability.PrecisionAcceleration.MillimetersPerSecondSquared);
        long forward;
        if (targetForwardVelocity is { } target)
        {
            Int128 difference = (Int128)ClampTargetForwardVelocity(target, capability) - ForwardVelocity(state);
            forward = (long)Int128.Clamp(difference * FullScale / SampleDuration.Milliseconds, -precision, primary);
        }
        else
        {
            int instruction = Axis(input, ManualFlightInput.Forward, ManualFlightInput.ReverseOrBrake);
            forward = instruction switch { 1 => primary, -1 => -precision, _ => 0 };
        }

        long lateral = Axis(input, ManualFlightInput.StrafeRight, ManualFlightInput.StrafeLeft) * precision;
        var requested = new ShipRelativeThrustAllocation((ulong)Math.Max(forward, 0), Math.Min(forward, 0), lateral);
        if (ManeuverHeadingProjection.TryProject(state.Heading, requested, capability.PrimaryAcceleration,
                capability.PrecisionAcceleration, out ShipAcceleration acceleration)) return acceleration;

        int scale = FindLegalScale(factor => ManeuverThrustEnvelope.Contains(Scale(requested, factor),
            capability.PrimaryAcceleration, capability.PrecisionAcceleration));
        if (!ManeuverHeadingProjection.TryProject(state.Heading, Scale(requested, scale), capability.PrimaryAcceleration,
                capability.PrecisionAcceleration, out acceleration))
            throw new InvalidOperationException("Manual flight thrust must fit the published acceleration range.");
        return acceleration;
    }

    /// <summary>Brakes against the full velocity vector and limits acceleration to the requested ending speed.</summary>
    private static ShipAcceleration BrakeVector(ShipVelocity velocity, ulong speed, long targetSpeed, ulong maximumRate)
    {
        if (speed <= (ulong)targetSpeed) return ShipAcceleration.Zero;

        UInt128 rate = (UInt128)(speed - (ulong)targetSpeed) * FullScale / SampleDuration.Milliseconds;
        UInt128 applied = UInt128.Min(maximumRate, rate);
        return new ShipAcceleration(
            checked((long)ManeuverKinematics.RoundSignedRatio(-(Int128)velocity.MillimetersPerSecondX * (Int128)applied, speed)),
            checked((long)ManeuverKinematics.RoundSignedRatio(-(Int128)velocity.MillimetersPerSecondY * (Int128)applied, speed)));
    }

    /// <summary>Limits the endpoint; the complete constant-acceleration segment stays in the convex speed envelope.</summary>
    private static ShipAcceleration LimitSpeed(ShipVelocity velocity, PreciseManeuverRemainder remainder,
        ShipAcceleration acceleration, ulong maximum)
    {
        if (IsLegal(acceleration)) return acceleration;
        int scale = FindLegalScale(factor => IsLegal(Scale(acceleration, factor)));
        return Scale(acceleration, scale);

        bool IsLegal(ShipAcceleration candidate) => ManeuverVector.SpeedMagnitude(new ShipVelocity(
            EndComponent(velocity.MillimetersPerSecondX, remainder.VelocityX, candidate.MillimetersPerSecondSquaredX),
            EndComponent(velocity.MillimetersPerSecondY, remainder.VelocityY, candidate.MillimetersPerSecondSquaredY))) <= maximum;
    }

    /// <summary>Finds the largest admitted integer per-mille factor for a thrust or velocity envelope.</summary>
    private static int FindLegalScale(Func<int, bool> admissible)
    {
        int low = 0;
        int high = FullScale;
        while (low < high)
        {
            int middle = low + (high - low + 1) / 2;
            if (admissible(middle)) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    private static long EndComponent(long velocity, long remainder, long acceleration) => checked((long)
        ManeuverKinematics.RoundSignedRatio((Int128)velocity * FullScale + remainder
            + (Int128)acceleration * SampleDuration.Milliseconds, FullScale));

    private static ShipRelativeThrustAllocation Scale(ShipRelativeThrustAllocation allocation, int factor) => new(
        (ulong)((UInt128)allocation.PrimaryForwardMillimetersPerSecondSquared * (uint)factor / FullScale),
        Scale(allocation.PrecisionForwardMillimetersPerSecondSquared, factor),
        Scale(allocation.PrecisionLateralMillimetersPerSecondSquared, factor));

    private static ShipAcceleration Scale(ShipAcceleration acceleration, int factor) => new(
        Scale(acceleration.MillimetersPerSecondSquaredX, factor), Scale(acceleration.MillimetersPerSecondSquaredY, factor));

    private static long Scale(long component, int factor) => (long)((Int128)component * factor / FullScale);

    private static PreciseManeuverRemainder ClearVelocity(PreciseManeuverRemainder remainder) =>
        new(remainder.PositionX, remainder.PositionY, 0, 0, remainder.Heading);

    private static int Axis(ManualFlightInput input, ManualFlightInput positive, ManualFlightInput negative) =>
        ((input & positive) == 0 ? 0 : 1) - ((input & negative) == 0 ? 0 : 1);
}
