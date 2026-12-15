namespace GalaxyCommand.Simulation;

/// <summary>
/// Signed system-local acceleration in integer millimeters per simulated
/// second squared.
/// </summary>
public readonly record struct ShipAcceleration(
    long MillimetersPerSecondSquaredX,
    long MillimetersPerSecondSquaredY)
{
    public static ShipAcceleration Zero { get; } = new(0, 0);
}

/// <summary>
/// Signed angular rate in integer millidegrees per simulated second. Positive
/// values rotate clockwise.
/// </summary>
public readonly record struct ShipAngularRate(long MillidegreesPerSecond)
{
    public static ShipAngularRate Zero { get; } = new(0);
}

/// <summary>
/// Exact published kinematic state at one authoritative simulation timestamp.
/// </summary>
public readonly record struct ShipKinematicState(
    SystemPosition Position,
    ShipVelocity Velocity,
    ShipHeading Heading);

/// <summary>Retains fractional fixed-point state across sampled manual flight intervals.</summary>
internal readonly record struct PreciseManeuverRemainder
{
    internal const long PositionScale = 2_000_000_000;
    internal const long RateScale = 1_000;

    internal PreciseManeuverRemainder(long positionX, long positionY, long velocityX, long velocityY, long heading)
    {
        PositionX = Validate(positionX, PositionScale);
        PositionY = Validate(positionY, PositionScale);
        VelocityX = Validate(velocityX, RateScale);
        VelocityY = Validate(velocityY, RateScale);
        Heading = Validate(heading, RateScale);
    }

    internal long PositionX { get; }
    internal long PositionY { get; }
    internal long VelocityX { get; }
    internal long VelocityY { get; }
    internal long Heading { get; }
    internal static PreciseManeuverRemainder Zero { get; } = new(0, 0, 0, 0, 0);

    /// <summary>Rejects remainders that would exceed one half of a published unit.</summary>
    private static long Validate(long value, long scale)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, -scale / 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, scale / 2);
        return value;
    }
}

/// <summary>
/// One immutable bounded analytic segment with constant translational
/// acceleration and angular rate.
/// </summary>
public sealed record AnalyticManeuverSegment
{
    /// <summary>
    /// Creates a positive-duration segment. Evaluation is valid only from the
    /// inclusive start through the inclusive scheduled end boundary.
    /// </summary>
    public AnalyticManeuverSegment(
        SimulationTime startsAt,
        SimulationTime endsAt,
        ShipKinematicState start,
        ShipAcceleration acceleration,
        ShipAngularRate angularRate)
    {
        if (endsAt <= startsAt)
        {
            throw new ArgumentOutOfRangeException(
                nameof(endsAt),
                endsAt,
                "An analytic maneuver segment must have positive duration.");
        }

        StartsAt = startsAt;
        EndsAt = endsAt;
        Start = start;
        Acceleration = acceleration;
        AngularRate = angularRate;
    }

    public SimulationTime StartsAt { get; }

    public SimulationTime EndsAt { get; }

    public ShipKinematicState Start { get; }

    public ShipAcceleration Acceleration { get; }

    public ShipAngularRate AngularRate { get; }

    internal PreciseManeuverRemainder? StartRemainder { get; init; }

    /// <summary>
    /// Evaluates this segment directly from its immutable start state. A time
    /// outside the committed segment is rejected rather than extrapolated.
    /// </summary>
    public ShipKinematicState StateAt(SimulationTime time)
    {
        if (StartRemainder is not null)
            return EvaluatePrecise(time).State;

        return ManeuverKinematics.Evaluate(Start, Acceleration, AngularRate, ElapsedAt(time));
    }

    /// <summary>Retains the exact fractional position and rates when a manual interval is replaced.</summary>
    internal (ShipKinematicState State, PreciseManeuverRemainder Remainder) EvaluatePrecise(SimulationTime time) =>
        EvaluatePrecise(Start, StartRemainder ?? PreciseManeuverRemainder.Zero, Acceleration, AngularRate, ElapsedAt(time));

    /// <summary>Evaluates the same fixed-point step for forecasts and published geometry.</summary>
    internal static (ShipKinematicState State, PreciseManeuverRemainder Remainder) EvaluatePrecise(
        ShipKinematicState start, PreciseManeuverRemainder remainder, ShipAcceleration acceleration,
        ShipAngularRate angularRate, SimulationDuration elapsed)
    {
        if (elapsed == SimulationDuration.Zero) return (start, remainder);

        Int128 milliseconds = elapsed.Milliseconds;
        (long X, long PositionX) = EvaluatePosition(start.Position.Position.X.Units, start.Velocity.MillimetersPerSecondX,
            remainder.PositionX, remainder.VelocityX, acceleration.MillimetersPerSecondSquaredX, milliseconds);
        (long Y, long PositionY) = EvaluatePosition(start.Position.Position.Y.Units, start.Velocity.MillimetersPerSecondY,
            remainder.PositionY, remainder.VelocityY, acceleration.MillimetersPerSecondSquaredY, milliseconds);
        (long vx, long velocityX) = Quantize((Int128)start.Velocity.MillimetersPerSecondX * PreciseManeuverRemainder.RateScale
            + remainder.VelocityX + acceleration.MillimetersPerSecondSquaredX * milliseconds, PreciseManeuverRemainder.RateScale);
        (long vy, long velocityY) = Quantize((Int128)start.Velocity.MillimetersPerSecondY * PreciseManeuverRemainder.RateScale
            + remainder.VelocityY + acceleration.MillimetersPerSecondSquaredY * milliseconds, PreciseManeuverRemainder.RateScale);
        Int128 revolution = ShipHeading.MillidegreesPerRevolution * PreciseManeuverRemainder.RateScale;
        Int128 exactHeading = (Int128)start.Heading.Millidegrees * PreciseManeuverRemainder.RateScale
            + remainder.Heading + angularRate.MillidegreesPerSecond * milliseconds;
        // Canonicalize before rounding so a half-unit at the wrap keeps the same published heading after renewal.
        Int128 canonicalHeading = (exactHeading % revolution + revolution) % revolution;
        (long heading, long angleRemainder) = Quantize(canonicalHeading, PreciseManeuverRemainder.RateScale);
        return (new ShipKinematicState(new SystemPosition(start.Position.SystemId,
            new SpatialPosition(new SpatialCoordinate(X), new SpatialCoordinate(Y))), new ShipVelocity(vx, vy),
            new ShipHeading((uint)heading)), new PreciseManeuverRemainder(PositionX, PositionY, velocityX, velocityY, angleRemainder));
    }

    /// <summary>Validates the interval bound for both legacy and fractional evaluation.</summary>
    private SimulationDuration ElapsedAt(SimulationTime time)
    {
        if (time < StartsAt || time > EndsAt)
        {
            throw new ArgumentOutOfRangeException(
                nameof(time),
                time,
                $"Maneuver time must be within {StartsAt.Milliseconds} through {EndsAt.Milliseconds} ms.");
        }

        return new SimulationDuration(time.Milliseconds - StartsAt.Milliseconds);
    }

    /// <summary>Uses exact accumulated coordinates so repartitioning coasting cannot lose sub-meter travel.</summary>
    private static (long Value, long Remainder) EvaluatePosition(long position, long velocity, long positionRemainder,
        long velocityRemainder, long acceleration, Int128 milliseconds) => Quantize(checked(
            (Int128)position * PreciseManeuverRemainder.PositionScale + positionRemainder
            + ((Int128)velocity * PreciseManeuverRemainder.RateScale + velocityRemainder) * milliseconds * 2
            + (Int128)acceleration * milliseconds * milliseconds), PreciseManeuverRemainder.PositionScale);

    private static (long Value, long Remainder) Quantize(Int128 numerator, long scale)
    {
        long value = checked((long)ManeuverKinematics.RoundSignedRatio(numerator, (UInt128)scale));
        return (value, checked((long)(numerator - (Int128)value * scale)));
    }
}

/// <summary>
/// Shared fixed-point equations for analytic phases and future fine-grained
/// interaction steps.
/// </summary>
public static class ManeuverKinematics
{
    private const ulong MillisecondsPerSecond = 1_000;
    private const ulong PositionDenominator = 2_000_000_000;

    /// <summary>
    /// Evaluates constant translational acceleration and angular rate directly
    /// from a phase start. Published components use nearest-unit rounding with
    /// exact half units rounded away from zero. Overflow rejects the result.
    /// </summary>
    public static ShipKinematicState Evaluate(
        ShipKinematicState start,
        ShipAcceleration acceleration,
        ShipAngularRate angularRate,
        SimulationDuration elapsed)
    {
        if (elapsed == SimulationDuration.Zero)
        {
            return start;
        }

        return new ShipKinematicState(
            new SystemPosition(
                start.Position.SystemId,
                new SpatialPosition(
                    EvaluatePosition(
                        start.Position.Position.X,
                        start.Velocity.MillimetersPerSecondX,
                        acceleration.MillimetersPerSecondSquaredX,
                        elapsed.Milliseconds),
                    EvaluatePosition(
                        start.Position.Position.Y,
                        start.Velocity.MillimetersPerSecondY,
                        acceleration.MillimetersPerSecondSquaredY,
                        elapsed.Milliseconds))),
            new ShipVelocity(
                EvaluateVelocity(
                    start.Velocity.MillimetersPerSecondX,
                    acceleration.MillimetersPerSecondSquaredX,
                    elapsed.Milliseconds),
                EvaluateVelocity(
                    start.Velocity.MillimetersPerSecondY,
                    acceleration.MillimetersPerSecondSquaredY,
                    elapsed.Milliseconds)),
            EvaluateHeading(start.Heading, angularRate, elapsed.Milliseconds));
    }

    /// <summary>
    /// Evaluates one position component from the unrounded phase-start terms so
    /// intermediate velocity publication cannot alter analytic displacement.
    /// </summary>
    private static SpatialCoordinate EvaluatePosition(
        SpatialCoordinate start,
        long startVelocity,
        long acceleration,
        ulong elapsedMilliseconds)
    {
        Int128 elapsed = elapsedMilliseconds;
        Int128 velocityTerm = checked(
            (Int128)startVelocity * elapsed * 2_000);
        Int128 accelerationTerm = checked(
            (Int128)acceleration * elapsed * elapsed);
        Int128 displacement = RoundSignedRatio(
            checked(velocityTerm + accelerationTerm),
            PositionDenominator);
        return new SpatialCoordinate(checked(
            (long)((Int128)start.Units + displacement)));
    }

    /// <summary>
    /// Evaluates one velocity component and rejects values outside its signed
    /// fixed-point representation.
    /// </summary>
    private static long EvaluateVelocity(
        long startVelocity,
        long acceleration,
        ulong elapsedMilliseconds)
    {
        Int128 delta = RoundSignedRatio(
            checked((Int128)acceleration * elapsedMilliseconds),
            MillisecondsPerSecond);
        return checked((long)((Int128)startVelocity + delta));
    }

    /// <summary>
    /// Evaluates signed rotation and canonicalizes the published heading only
    /// after rounding the phase-relative angular displacement.
    /// </summary>
    private static ShipHeading EvaluateHeading(
        ShipHeading start,
        ShipAngularRate angularRate,
        ulong elapsedMilliseconds)
    {
        Int128 delta = RoundSignedRatio(
            checked((Int128)angularRate.MillidegreesPerSecond
                * elapsedMilliseconds),
            MillisecondsPerSecond);
        Int128 canonical = ((Int128)start.Millidegrees + delta)
            % ShipHeading.MillidegreesPerRevolution;
        if (canonical < 0)
        {
            canonical += ShipHeading.MillidegreesPerRevolution;
        }

        return new ShipHeading((uint)canonical);
    }

    /// <summary>
    /// Rounds a signed exact ratio to nearest, with half-unit ties away from
    /// zero, without negating <see cref="Int128.MinValue"/>.
    /// </summary>
    internal static Int128 RoundSignedRatio(
        Int128 numerator,
        UInt128 denominator)
    {
        ArgumentOutOfRangeException.ThrowIfZero(denominator);

        bool negative = numerator < 0;
        UInt128 magnitude = negative
            ? (UInt128)(-(numerator + 1)) + 1
            : (UInt128)numerator;
        (UInt128 quotient, UInt128 remainder) = UInt128.DivRem(magnitude, denominator);
        UInt128 half = denominator / 2;
        if (remainder > half
            || denominator % 2 == 0 && remainder == half)
        {
            quotient++;
        }

        UInt128 negativeLimit = (UInt128)Int128.MaxValue + 1;
        if (!negative && quotient > (UInt128)Int128.MaxValue
            || negative && quotient > negativeLimit)
        {
            throw new OverflowException("The rounded fixed-point result exceeds Int128 range.");
        }

        if (!negative)
        {
            return (Int128)quotient;
        }

        return quotient == negativeLimit
            ? Int128.MinValue
            : -(Int128)quotient;
    }
}
