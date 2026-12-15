using System.Numerics;

namespace GalaxyCommand.Simulation;

/// <summary>
/// Stock calibration of the radial drag curve in authoritative fixed-point units.
/// Live thrust can change without changing the hull's drag curve.
/// </summary>
internal sealed class RadialDragProfile
{
    private readonly ulong _floor;
    private readonly ulong _stockThrustAboveFloor;
    private readonly UInt128 _referenceSpeedSquared;

    /// <summary>Calibrates the quadratic term so stock forward thrust balances drag at the reference speed.</summary>
    internal RadialDragProfile(ManeuverAcceleration stockForwardThrust, ManeuverAcceleration lowSpeedDrag,
        ManeuverSpeed ordinaryReferenceSpeed)
    {
        _floor = lowSpeedDrag.MillimetersPerSecondSquared;
        ulong stock = stockForwardThrust.MillimetersPerSecondSquared;
        ulong referenceSpeed = ordinaryReferenceSpeed.MillimetersPerSecond;
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(_floor, stock, nameof(lowSpeedDrag));
        ArgumentOutOfRangeException.ThrowIfZero(referenceSpeed, nameof(ordinaryReferenceSpeed));
        StockForwardThrust = stockForwardThrust;
        LowSpeedDrag = lowSpeedDrag;
        StockOrdinarySpeed = ordinaryReferenceSpeed;
        _stockThrustAboveFloor = stock - _floor;
        _referenceSpeedSquared = (UInt128)referenceSpeed * referenceSpeed;
    }

    internal ManeuverAcceleration StockForwardThrust { get; }
    internal ManeuverAcceleration LowSpeedDrag { get; }
    internal ManeuverSpeed StockOrdinarySpeed { get; }

    /// <summary>Detects when the quadratic drag slope would change velocity too strongly for an explicit step.</summary>
    internal bool RequiresImplicitStep(ulong speed, ulong milliseconds)
    {
        UInt128 slope = (UInt128)_stockThrustAboveFloor * speed;
        const ulong HalfRateScale = PreciseManeuverRemainder.RateScale / 2;
        if (slope <= _referenceSpeedSquared) return false;

        // The radial derivative is 2ks. Keep the exact comparison and widen only for extreme authored speeds.
        return _referenceSpeedSquared <= UInt128.MaxValue / HalfRateScale
            ? slope > _referenceSpeedSquared * HalfRateScale / milliseconds
            : (BigInteger)slope * milliseconds > (BigInteger)_referenceSpeedSquared * HalfRateScale;
    }

    /// <summary>Returns the nearest bounded drag magnitude, with zero drag for a stationary ship.</summary>
    internal ulong DragRateAt(ulong speed, ulong ceiling = long.MaxValue)
    {
        if (speed == 0) return 0;
        if (ceiling <= _floor) return ceiling;

        UInt128 speedSquared = (UInt128)speed * speed;
        ulong remaining = ceiling - _floor;
        if (speedSquared <= UInt128.MaxValue / _stockThrustAboveFloor)
        {
            UInt128 numerator = speedSquared * _stockThrustAboveFloor;
            UInt128 quadratic = numerator / _referenceSpeedSquared;
            UInt128 remainder = numerator % _referenceSpeedSquared;
            if (remainder >= _referenceSpeedSquared - remainder) quadratic++;
            return _floor + (ulong)UInt128.Min(quadratic, remaining);
        }

        // The signed coordinate model can still carry a velocity whose squared magnitude
        // times an authored acceleration exceeds UInt128. Widen only on that path.
        BigInteger wideNumerator = (BigInteger)speedSquared * _stockThrustAboveFloor;
        BigInteger denominator = (BigInteger)_referenceSpeedSquared;
        BigInteger rounded = (wideNumerator + denominator / 2) / denominator;
        return _floor + (ulong)BigInteger.Min(rounded, remaining);
    }

    /// <summary>Finds the highest whole speed at or below equilibrium for the supplied live thrust.</summary>
    internal ulong EquilibriumSpeed(ulong forwardThrust)
    {
        if (forwardThrust <= _floor) return 0;

        ulong thrustAboveFloor = forwardThrust - _floor;
        if (_referenceSpeedSquared <= UInt128.MaxValue / thrustAboveFloor)
            return ManeuverVector.IntegerSquareRoot(_referenceSpeedSquared * thrustAboveFloor / _stockThrustAboveFloor);

        BigInteger speedSquared = (BigInteger)_referenceSpeedSquared * thrustAboveFloor / _stockThrustAboveFloor;
        return ManeuverVector.IntegerSquareRoot(checked((UInt128)speedSquared));
    }

    /// <summary>Adds one drag vector opposite the ship's velocity to the requested world-space thrust.</summary>
    internal ShipAcceleration NetAccelerationAt(ShipVelocity velocity, ShipAcceleration thrust, ulong dragCeiling = long.MaxValue) =>
        NetAccelerationAtSpeed(velocity, thrust, ManeuverVector.SpeedMagnitude(velocity), dragCeiling);

    /// <summary>Uses a previously resolved speed for a velocity sample already checked for stability.</summary>
    internal ShipAcceleration NetAccelerationAtSpeed(ShipVelocity velocity, ShipAcceleration thrust, ulong speed,
        ulong dragCeiling = long.MaxValue)
    {
        if (speed == 0) return thrust;

        ulong drag = DragRateAt(speed, Math.Min(dragCeiling, (ulong)long.MaxValue));
        return new ShipAcceleration(
            checked(thrust.MillimetersPerSecondSquaredX - DragComponent(velocity.MillimetersPerSecondX, drag, speed)),
            checked(thrust.MillimetersPerSecondSquaredY - DragComponent(velocity.MillimetersPerSecondY, drag, speed)));
    }

    private static long DragComponent(long velocity, ulong drag, ulong speed) =>
        checked((long)ManeuverKinematics.RoundSignedRatio((Int128)velocity * drag, speed));
}
