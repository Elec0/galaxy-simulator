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

    /// <summary>Translates manual inputs into the shared deterministic thrust-and-drag interval.</summary>
    internal static AnalyticManeuverSegment PlanInterval(SimulationTime now, ShipKinematicState state,
        EffectiveShipManeuverCapability capability, ManualFlightInput input, long? targetForwardVelocity, bool brake,
        AnalyticManeuverSegment? previous = null)
    {
        PreciseManeuverRemainder remainder = previous?.EvaluatePrecise(now).Remainder ?? PreciseManeuverRemainder.Zero;
        RadialFlightCapability radial = RadialFlightCapability.From(capability);
        int turning = Axis(input, ManualFlightInput.TurnRight, ManualFlightInput.TurnLeft);
        var angularRate = new ShipAngularRate(checked(turning * (long)capability.TurnRate.MillidegreesPerSecond));
        ShipHeading midpointHeading = MidpointHeading(state.Heading, remainder.Heading, angularRate, SampleDuration);
        if (brake)
            return ThrustAndDragMotion.PlanBrakeInterval(now, SampleDuration, state, remainder, radial.Drag,
                RadialBrakeThrust(state.Velocity, midpointHeading, radial), angularRate);

        ShipAcceleration thrust = ResolveThrust(state.Velocity, midpointHeading, radial, input, targetForwardVelocity);
        return ThrustAndDragMotion.PlanThrustInterval(now, SampleDuration, state, remainder, radial.Drag, thrust, angularRate);
    }

    internal static long ForwardVelocity(ShipKinematicState state) => ManeuverHeadingProjection.ForwardVelocity(state.Heading, state.Velocity);

    internal static long ClampTargetForwardVelocity(long target, EffectiveShipManeuverCapability capability) =>
        ClampTargetForwardVelocity(target, RadialFlightCapability.From(capability));

    private static long ClampTargetForwardVelocity(long target, RadialFlightCapability capability) => Math.Clamp(target,
        -checked((long)capability.Drag.EquilibriumSpeed(capability.Reverse)), checked((long)capability.OrdinaryEquilibrium));

    /// <summary>Uses each commanded axis at its own limit and compensates drag when holding a throttle target.</summary>
    private static ShipAcceleration ResolveThrust(ShipVelocity velocity, ShipHeading heading, RadialFlightCapability capability,
        ManualFlightInput input, long? targetForwardVelocity)
    {
        long positive = checked((long)capability.Forward);
        long negative = -checked((long)capability.Reverse);
        long forward;
        if (targetForwardVelocity is { } target)
        {
            long longitudinal = ManeuverHeadingProjection.ForwardVelocity(heading, velocity);
            long demand = ClampTargetForwardVelocity(target, capability);
            // Brake to zero before applying propulsion in the opposite direction.
            if (longitudinal != 0 && Math.Sign(longitudinal) != Math.Sign(demand)) demand = 0;
            Int128 desired = ((Int128)demand - longitudinal) * FullScale / SampleDuration.Milliseconds;
            ShipAcceleration coasting = capability.Drag.NetAccelerationAt(velocity, ShipAcceleration.Zero);
            long dragAlongNose = ManeuverHeadingProjection.ForwardVelocity(heading,
                new ShipVelocity(coasting.MillimetersPerSecondSquaredX, coasting.MillimetersPerSecondSquaredY));
            forward = (long)Int128.Clamp(desired - dragAlongNose, negative, positive);
        }
        else
        {
            int instruction = Axis(input, ManualFlightInput.Forward, ManualFlightInput.ReverseOrBrake);
            forward = instruction switch { 1 => positive, -1 => negative, _ => 0 };
        }

        long lateral = Axis(input, ManualFlightInput.StrafeRight, ManualFlightInput.StrafeLeft) switch
        {
            1 => checked((long)capability.Right),
            -1 => -checked((long)capability.Left),
            _ => 0,
        };
        return ManeuverHeadingProjection.ProjectIndependent(heading, forward, lateral);
    }

    /// <summary>Chooses the strongest opposing thrust that fits both signed ship-relative limits.</summary>
    internal static ulong RadialBrakeThrust(ShipVelocity velocity, ShipHeading heading, RadialFlightCapability capability)
    {
        if (velocity == ShipVelocity.Zero) return 0;
        return new RadialBrakeAxes(heading).Thrust(velocity, ManeuverVector.SpeedMagnitude(velocity), capability);
    }

    /// <summary>Uses one fixed heading basis for all radial brake samples until the hull turns.</summary>
    internal readonly struct RadialBrakeAxes
    {
        private readonly ManeuverHeadingProjection.VelocityAxis forward;
        private readonly ManeuverHeadingProjection.VelocityAxis lateral;

        internal RadialBrakeAxes(ShipHeading heading)
        {
            forward = new ManeuverHeadingProjection.VelocityAxis(heading);
            lateral = new ManeuverHeadingProjection.VelocityAxis(
                new ShipHeading((heading.Millidegrees + 90_000) % ShipHeading.MillidegreesPerRevolution));
        }

        internal ulong Thrust(ShipVelocity velocity, ulong speed, RadialFlightCapability capability)
        {
            UInt128 forwardLimit = BrakeAxisLimit(forward.Project(velocity), speed, capability.Forward, capability.Reverse);
            UInt128 lateralLimit = BrakeAxisLimit(lateral.Project(velocity), speed, capability.Right, capability.Left);
            return (ulong)UInt128.Min((UInt128)long.MaxValue, UInt128.Min(forwardLimit, lateralLimit));
        }
    }

    private static UInt128 BrakeAxisLimit(long component, ulong speed, ulong positiveThrust, ulong negativeThrust) =>
        component == 0 ? UInt128.MaxValue :
        (UInt128)(component < 0 ? positiveThrust : negativeThrust) * speed / (UInt128)Int128.Abs(component);

    /// <summary>Projects commanded thrust halfway through the fixed interval, retaining fractional heading.</summary>
    internal static ShipHeading MidpointHeading(ShipHeading heading, long remainder, ShipAngularRate angularRate,
        SimulationDuration duration)
    {
        Int128 angle = 2 * ((Int128)heading.Millidegrees * FullScale + remainder)
            + (Int128)angularRate.MillidegreesPerSecond * duration.Milliseconds;
        Int128 revolution = (Int128)ShipHeading.MillidegreesPerRevolution * FullScale * 2;
        Int128 normalized = (angle % revolution + revolution) % revolution;
        return new ShipHeading((uint)ManeuverKinematics.RoundSignedRatio(normalized, 2 * FullScale));
    }

    private static int Axis(ManualFlightInput input, ManualFlightInput positive, ManualFlightInput negative) =>
        ((input & positive) == 0 ? 0 : 1) - ((input & negative) == 0 ? 0 : 1);
}
