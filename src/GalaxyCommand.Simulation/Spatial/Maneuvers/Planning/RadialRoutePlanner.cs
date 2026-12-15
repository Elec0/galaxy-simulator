using System.Diagnostics.CodeAnalysis;

namespace GalaxyCommand.Simulation;

/// <summary>Chooses a complete ordinary or cruise route using the same fixed-point samples as manual flight.</summary>
internal static class RadialRoutePlanner
{
    private const int MaximumSamplesPerStage = 8_000;
    private const int MaximumPrecisionPasses = 4;
    private const int CourseToleranceMillidegrees = 1_000;
    private static SimulationDuration Step => ManualFlightMotion.SampleDuration;

    internal static bool TryPlan(SimulationTime startsAt, ShipKinematicState start, PreciseManeuverRemainder remainder,
        SystemPosition destination, ShipHeading? finalHeading, EffectiveShipManeuverCapability capability,
        [NotNullWhen(true)] out RadialRoutePlan? plan) =>
        TryPlanWithCruiseOption(startsAt, start, remainder, destination, finalHeading, capability, true, out plan);

    /// <summary>Compares complete candidate arrival times and gives deterministic ties to ordinary flight.</summary>
    internal static bool TryPlanWithCruiseOption(SimulationTime startsAt, ShipKinematicState start,
        PreciseManeuverRemainder remainder, SystemPosition destination, ShipHeading? finalHeading,
        EffectiveShipManeuverCapability capability, bool allowCruise, [NotNullWhen(true)] out RadialRoutePlan? plan)
    {
        if (start.Position.SystemId != destination.SystemId)
            throw new ArgumentException("A radial route requires a destination in the starting system.", nameof(destination));

        var origin = new Cursor(startsAt, start, remainder);
        RadialFlightCapability radial = RadialFlightCapability.From(capability);
        RadialRoutePlan? ordinary = Candidate(origin, destination, finalHeading, capability.TurnRate, radial, false)
            ?? PrecisionCandidate(origin, destination, finalHeading, capability.TurnRate, radial);
        RadialRoutePlan? cruise = allowCruise
            ? Candidate(origin, destination, finalHeading, capability.TurnRate, radial, true) : null;
        plan = cruise is not null && (ordinary is null || cruise.EndsAt < ordinary.EndsAt) ? cruise : ordinary;
        return plan is not null;
    }

    /// <summary>Finishes each candidate at the exact published position and zero published velocity.</summary>
    private static RadialRoutePlan? Candidate(Cursor origin, SystemPosition destination, ShipHeading? finalHeading,
        ManeuverTurnRate turn, RadialFlightCapability capability, bool cruise)
    {
        try
        {
            var route = new RouteBuilder(origin);
            if (!Approach(route, destination, turn, capability, cruise)) return null;

            // Fixed-point component rounding can leave a small lateral error on a long off-axis leg.
            // Fly the remaining distance under the same ordinary thrust and drag rather than snapping position.
            for (int corrections = 0; route.At.State.Position != destination && corrections < MaximumPrecisionPasses; corrections++)
                if (!Approach(route, destination, turn, capability, false)) return null;

            if (route.At.State.Position != destination || route.At.State.Velocity != ShipVelocity.Zero) return null;
            if (finalHeading is { } heading) AppendTurn(route, heading, turn);
            if (route.At.State.Position != destination || !ManeuverArrival.EvaluateTerminal(route.At.State, destination, finalHeading).IsSatisfied)
                return null;

            return route.Finish();
        }
        catch (OverflowException)
        {
            // An unrepresentable candidate cannot publish a partial route.
            return null;
        }
    }

    /// <summary>Tracks an exact low-thrust trajectory if full thrust is too coarse or stiff for the sampled approach.</summary>
    private static RadialRoutePlan? PrecisionCandidate(Cursor origin, SystemPosition destination, ShipHeading? finalHeading,
        ManeuverTurnRate turn, RadialFlightCapability capability)
    {
        try
        {
            var route = new RouteBuilder(origin);
            Direction aim = Direction.To(origin, destination);
            if (origin.State.Velocity != ShipVelocity.Zero
                && !BrakeWhileTurning(route, capability, aim.IsZero ? origin.State.Heading : aim.Heading, turn)) return null;

            Cursor at = route.At;
            if (at.State.Position == destination)
            {
                if (finalHeading is { } heading) AppendTurn(route, heading, turn);
                return route.Finish();
            }

            ulong directionalLimit = Math.Min(Math.Min(capability.Forward, capability.Reverse),
                Math.Min(capability.Left, capability.Right));
            if (!RadialWaypointPlanner.TryTrackEndpoint(at.At, at.State, at.Remainder, destination,
                finalHeading ?? at.State.Heading, ShipVelocity.Zero, turn, capability.Drag, directionalLimit,
                out IReadOnlyList<AnalyticManeuverSegment> samples)) return null;

            ulong halfway = at.At.Milliseconds + (samples[^1].EndsAt.Milliseconds - at.At.Milliseconds) / 2;
            foreach (AnalyticManeuverSegment sample in samples)
                route.Append(sample.StartsAt.Milliseconds < halfway ? ManeuverPhaseKind.Accelerate : ManeuverPhaseKind.ActiveBrake,
                    sample);

            return route.At.State.Position == destination ? route.Finish() : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Plans one directed approach, retaining compatible incoming motion and braking before a large reorientation.</summary>
    private static bool Approach(RouteBuilder route, SystemPosition destination, ManeuverTurnRate turn,
        RadialFlightCapability capability, bool cruise)
    {
        Cursor at = route.At;
        Direction aim = Direction.To(at, destination);
        if (at.State.Velocity != ShipVelocity.Zero && (aim.IsZero || !aim.CanContinue(at.State)))
        {
            if (!BrakeWhileTurning(route, capability, aim.IsZero ? at.State.Heading : aim.Heading, turn)) return false;
            at = route.At;
            aim = Direction.To(at, destination);
        }

        if (aim.IsZero || at.State.Position == destination && at.State.Velocity == ShipVelocity.Zero) return !cruise;
        if (at.State.Velocity == ShipVelocity.Zero) AppendTurn(route, aim.Heading, turn);

        if (cruise && !AppendCruiseEntry(route, destination, aim, capability)) return false;
        return AppendTranslation(route, destination, aim, capability, cruise);
    }

    /// <summary>Applies ordinary full thrust until the shared speed and alignment rule admits cruise.</summary>
    private static bool AppendCruiseEntry(RouteBuilder route, SystemPosition destination, Direction aim,
        RadialFlightCapability capability)
    {
        ShipAcceleration thrust = Forward(route.At.State, capability.Forward);
        for (int sample = 0; sample < MaximumSamplesPerStage && aim.Remaining(route.At, destination) > 0; sample++)
        {
            if (RadialCruisePolicy.MayEngage(route.At.State, capability.OrdinaryEquilibrium)) return true;

            route.Append(ManeuverPhaseKind.Accelerate, Propel(route.At, capability.Drag, thrust));
        }

        return false;
    }

    /// <summary>Finds the supported propulsion time whose actual dropout and brake fit the available distance.</summary>
    private static bool AppendTranslation(RouteBuilder route, SystemPosition destination, Direction aim,
        RadialFlightCapability capability, bool cruise)
    {
        Cursor seed = route.At;
        Cursor? minimum = Stop(seed, capability, cruise);
        if (minimum is null) return false;
        Int128 minimumRemaining = aim.Remaining(minimum.Value, destination);
        if (minimumRemaining <= 0)
        {
            // A moving start can already need the entire remaining distance to stop.
            return !cruise && Stop(seed, capability, false, route) is not null;
        }

        List<AnalyticManeuverSegment> outbound = SampleOutbound(seed, destination, aim, capability, cruise);
        if (outbound.Count == 0) return false;

        Cursor atLimit = Cursor.After(outbound[^1], outbound[^1].EndsAt);
        Cursor? limitStop = Stop(atLimit, capability, cruise);
        if (limitStop is null) return false;
        ulong maximum = atLimit.At.Milliseconds - seed.At.Milliseconds;
        ManeuverPhaseKind propulsion = cruise ? ManeuverPhaseKind.CruiseTravel : ManeuverPhaseKind.Accelerate;
        Int128 limitRemaining = aim.Remaining(limitStop.Value, destination);
        if (limitRemaining >= 0)
        {
            AppendOutbound(route, outbound, maximum, propulsion);
            if (!TryAppendHold(route, aim, limitRemaining, capability, cruise)) return false;
        }
        else
        {
            ulong duration = FindPropulsionDuration(seed, outbound, maximum, destination, aim, capability, cruise,
                minimumRemaining, limitRemaining);
            if (cruise && duration == 0) return false;
            AppendOutbound(route, outbound, duration, propulsion);
        }

        return Stop(route.At, capability, cruise, route) is not null;
    }

    /// <summary>Samples changing thrust only until it crosses the goal or reaches a sustainable speed for a long leg.</summary>
    private static List<AnalyticManeuverSegment> SampleOutbound(Cursor seed, SystemPosition destination, Direction aim,
        RadialFlightCapability capability, bool cruise)
    {
        ulong sustainable = cruise
            ? capability.Drag.EquilibriumSpeed(checked(capability.Forward * RadialCruisePolicy.PeakThrustMultiplier))
            : capability.OrdinaryEquilibrium;
        // Stop sampling before an asymptotic equilibrium. The remainder can be held with drag-compensating thrust.
        ulong holdThreshold = (ulong)((UInt128)sustainable * 999 / 1_000);
        ShipAcceleration thrust = Forward(seed.State, capability.Forward);
        var samples = new List<AnalyticManeuverSegment>();
        Cursor sample = seed;
        do
        {
            AnalyticManeuverSegment interval = cruise
                ? RadialCruisePolicy.PlanCruiseInterval(sample.At, Step, sample.State, sample.Remainder, capability.Drag,
                    capability.Forward, new SimulationDuration(sample.At.Milliseconds - seed.At.Milliseconds),
                    ShipAngularRate.Zero, capability.OrdinaryEquilibrium)
                : Propel(sample, capability.Drag, thrust);
            samples.Add(interval);
            sample = Cursor.After(interval, interval.EndsAt);
        } while (samples.Count < MaximumSamplesPerStage && aim.Remaining(sample, destination) > 0
            && (ManeuverVector.SpeedMagnitude(sample.State.Velocity) < holdThreshold
                || cruise && sample.At.Milliseconds - seed.At.Milliseconds < RadialCruisePolicy.RampMilliseconds));

        return samples;
    }

    /// <summary>Finds the last whole millisecond before the braking endpoint passes the destination.</summary>
    private static ulong FindPropulsionDuration(Cursor seed, List<AnalyticManeuverSegment> outbound, ulong maximum,
        SystemPosition destination, Direction aim, RadialFlightCapability capability, bool cruise,
        Int128 lowRemaining, Int128 highRemaining)
    {
        ulong low = 0;
        ulong high = maximum;
        int interpolationAttempts = 0;
        while (high - low > 1)
        {
            ulong width = high - low;
            // Interpolate the distance first to avoid repeatedly simulating the whole braking tail.
            // An uneven response still narrows under bisection after a fixed number of attempts.
            ulong offset = width / 2;
            if (interpolationAttempts++ < 4 && width > 4 && lowRemaining > 0 && highRemaining < 0)
            {
                Int128 before = lowRemaining >> 16;
                Int128 distance = (lowRemaining - highRemaining) >> 16;
                if (distance > 0) offset = (ulong)Int128.Clamp(before * width / distance, 1, width - 1);
            }

            ulong elapsed = low + offset;
            AnalyticManeuverSegment interval = outbound[(int)((elapsed - 1) / Step.Milliseconds)];
            Cursor candidate = Cursor.After(interval, seed.At.Add(new SimulationDuration(elapsed)));
            Cursor? stop = Stop(candidate, capability, cruise);
            Int128 remaining = stop is { } endpoint ? aim.Remaining(endpoint, destination) : 0;
            if (stop is not null && remaining >= 0)
            {
                low = elapsed;
                lowRemaining = remaining;
            }
            else
            {
                high = elapsed;
                highRemaining = remaining;
            }
        }

        return low;
    }

    /// <summary>Publishes the chosen prefix, retaining the selected sample's acceleration through a partial final interval.</summary>
    private static void AppendOutbound(RouteBuilder route, List<AnalyticManeuverSegment> samples, ulong duration,
        ManeuverPhaseKind kind)
    {
        SimulationTime end = route.At.At.Add(new SimulationDuration(duration));
        foreach (AnalyticManeuverSegment sample in samples)
        {
            if (sample.StartsAt >= end) return;
            route.Append(kind, sample.EndsAt <= end ? sample : new AnalyticManeuverSegment(
                sample.StartsAt, end, sample.Start, sample.Acceleration, sample.AngularRate)
                { StartRemainder = sample.StartRemainder });
        }
    }

    /// <summary>Compresses steady travel into one constant-velocity interval backed by thrust equal to drag.</summary>
    private static bool TryAppendHold(RouteBuilder route, Direction aim, Int128 remaining,
        RadialFlightCapability capability, bool cruise)
    {
        Int128 rate = aim.PositionRate(route.At);
        if (rate <= 0 || remaining <= 0) return true;

        ulong duration = checked((ulong)(remaining / rate));
        if (duration == 0) return true;

        Cursor at = route.At;
        if (!CanHold(at.State, capability, cruise)) return false;

        route.Append(cruise ? ManeuverPhaseKind.CruiseTravel : ManeuverPhaseKind.CappedSpeedTravel,
            new AnalyticManeuverSegment(at.At, at.At.Add(new SimulationDuration(duration)), at.State,
                ShipAcceleration.Zero, ShipAngularRate.Zero) { StartRemainder = at.Remainder });
        return true;
    }

    /// <summary>Checks that the installed axes can supply the exact compensating force throughout a steady hold.</summary>
    private static bool CanHold(ShipKinematicState state, RadialFlightCapability capability, bool cruise)
    {
        if (cruise)
            return capability.Drag.DragRateAt(ManeuverVector.SpeedMagnitude(state.Velocity))
                <= (UInt128)capability.Forward * RadialCruisePolicy.PeakThrustMultiplier;

        ShipAcceleration deceleration = capability.Drag.NetAccelerationAt(state.Velocity, ShipAcceleration.Zero);
        var compensation = new ShipVelocity(-deceleration.MillimetersPerSecondSquaredX, -deceleration.MillimetersPerSecondSquaredY);
        long forward = ManeuverHeadingProjection.ForwardVelocity(state.Heading, compensation);
        var rightHeading = new ShipHeading((state.Heading.Millidegrees + 90_000) % ShipHeading.MillidegreesPerRevolution);
        long right = ManeuverHeadingProjection.ForwardVelocity(rightHeading, compensation);
        return forward >= -(Int128)capability.Reverse && forward <= (Int128)capability.Forward
            && right >= -(Int128)capability.Left && right <= (Int128)capability.Right;
    }

    /// <summary>Predicts or publishes drag-only cruise exit followed by the same radial braking used for manual X.</summary>
    private static Cursor? Stop(Cursor at, RadialFlightCapability capability, bool cruise, RouteBuilder? route = null)
    {
        ulong threshold = RadialCruisePolicy.EntrySpeed(capability.OrdinaryEquilibrium);
        ShipHeading? projectedHeading = null;
        ManualFlightMotion.RadialBrakeAxes brakeAxes = default;
        for (int sample = 0; sample < MaximumSamplesPerStage && at.State.Velocity != ShipVelocity.Zero; sample++)
        {
            ulong speed = ManeuverVector.SpeedMagnitude(at.State.Velocity);
            bool dropout = cruise && speed > threshold;
            // Unsteered cruise exit is the same radial slowdown sample with zero active brake thrust.
            ulong brake = 0;
            if (!dropout)
            {
                if (projectedHeading != at.State.Heading)
                {
                    projectedHeading = at.State.Heading;
                    brakeAxes = new ManualFlightMotion.RadialBrakeAxes(at.State.Heading);
                }
                brake = brakeAxes.Thrust(at.State.Velocity, speed, capability);
            }

            ShipAcceleration acceleration = ThrustAndDragMotion.MovingSlowdownAcceleration(at.State.Velocity,
                at.Remainder, speed, capability.Drag, brake, Step);
            SimulationTime end = at.At.Add(Step);

            if (route is null)
            {
                // Trial brake endpoints need only the exact state, so a rejected route allocates no brake geometry.
                (ShipKinematicState state, PreciseManeuverRemainder remainder) = AnalyticManeuverSegment.EvaluatePrecise(
                    at.State, at.Remainder, acceleration, ShipAngularRate.Zero, Step);
                at = new Cursor(end, state, remainder);
            }
            else
            {
                var interval = new AnalyticManeuverSegment(at.At, end, at.State, acceleration, ShipAngularRate.Zero)
                    { StartRemainder = at.Remainder };
                route.Append(dropout ? ManeuverPhaseKind.CruiseDropoutBrake : ManeuverPhaseKind.ActiveBrake, interval);
                at = route.At;
            }
        }

        return at.State.Velocity == ShipVelocity.Zero ? at : null;
    }

    /// <summary>Brakes the existing velocity while rotating the nose, with separate boundaries for the two completions.</summary>
    private static bool BrakeWhileTurning(RouteBuilder route, RadialFlightCapability capability, ShipHeading desired,
        ManeuverTurnRate limit)
    {
        (ulong duration, ShipAngularRate turn) = TurnTo(route.At, desired, limit);
        SimulationTime turnEnd = route.At.At.Add(new SimulationDuration(duration));
        for (int index = 0; index < MaximumSamplesPerStage && route.At.State.Velocity != ShipVelocity.Zero; index++)
        {
            Cursor at = route.At;
            bool turning = at.At < turnEnd;
            var step = turning ? new SimulationDuration(Math.Min(Step.Milliseconds, turnEnd.Milliseconds - at.At.Milliseconds)) : Step;
            ShipAngularRate rate = turning ? turn : ShipAngularRate.Zero;
            ShipHeading midpoint = ManualFlightMotion.MidpointHeading(at.State.Heading, at.Remainder.Heading, rate, step);
            ulong brake = ManualFlightMotion.RadialBrakeThrust(at.State.Velocity, midpoint, capability);
            route.Append(ManeuverPhaseKind.ActiveBrake, ThrustAndDragMotion.PlanBrakeInterval(at.At, step, at.State,
                at.Remainder, capability.Drag, brake, rate));
            if (turning && route.At.At == turnEnd && route.At.State.Velocity != ShipVelocity.Zero)
                route.FinishPhase();
        }

        if (route.At.State.Velocity != ShipVelocity.Zero) return false;
        if (route.At.At < turnEnd) AppendTurn(route, desired, limit);
        return true;
    }

    /// <summary>Rotates at the authored cap, preserving the exact moving remainder at the stationary join.</summary>
    private static void AppendTurn(RouteBuilder route, ShipHeading desired, ManeuverTurnRate limit)
    {
        Cursor at = route.At;
        (ulong duration, ShipAngularRate rate) = TurnTo(at, desired, limit);
        if (duration == 0) return;

        route.Append(ManeuverPhaseKind.Turn, new AnalyticManeuverSegment(at.At,
            at.At.Add(new SimulationDuration(duration)), at.State, ShipAcceleration.Zero, rate)
            { StartRemainder = at.Remainder });
    }

    /// <summary>Finds a constant rate and whole-millisecond turn duration within the authored angular cap.</summary>
    private static (ulong Duration, ShipAngularRate Rate) TurnTo(Cursor at, ShipHeading desired, ManeuverTurnRate limit)
    {
        int turn = at.State.Heading.ShortestTurnTo(desired);
        if (turn == 0) return (0, ShipAngularRate.Zero);

        Int128 delta = (Int128)turn * PreciseManeuverRemainder.RateScale - at.Remainder.Heading;
        ulong cap = limit.MillidegreesPerSecond;
        ulong duration = checked((ulong)((Int128.Abs(delta) + cap - 1) / cap));
        return (duration, new ShipAngularRate(checked((long)ManeuverKinematics.RoundSignedRatio(delta, duration))));
    }

    private static ShipAcceleration Forward(ShipKinematicState state, ulong thrust) =>
        ManeuverHeadingProjection.ProjectForward(state.Heading, new ManeuverAcceleration(thrust));

    private static AnalyticManeuverSegment Propel(Cursor at, RadialDragProfile drag, ShipAcceleration thrust) =>
        ThrustAndDragMotion.PlanThrustInterval(at.At, Step, at.State, at.Remainder, drag, thrust, ShipAngularRate.Zero);

    private readonly record struct Cursor(SimulationTime At, ShipKinematicState State, PreciseManeuverRemainder Remainder)
    {
        internal static Cursor After(AnalyticManeuverSegment interval, SimulationTime at)
        {
            (ShipKinematicState state, PreciseManeuverRemainder remainder) = interval.EvaluatePrecise(at);
            return new Cursor(at, state, remainder);
        }
    }

    private readonly record struct Direction(long X, long Y)
    {
        private const long Scale = 1_000_000_000;
        internal bool IsZero => X == 0 && Y == 0;
        internal ShipHeading Heading => ManeuverHeadingProjection.ResolveCourseHeading(X, Y);

        /// <summary>Normalizes the precise target delta to a bounded projection even at maximum coordinate separation.</summary>
        internal static Direction To(Cursor at, SystemPosition goal)
        {
            (Int128 x, Int128 y) = Delta(at, goal);
            Int128 largest = Int128.Max(Int128.Abs(x), Int128.Abs(y));
            return largest == 0 ? default : new Direction((long)(x * Scale / largest), (long)(y * Scale / largest));
        }

        /// <summary>Both nose and drift must already point toward the target for a moving approach to continue.</summary>
        internal bool CanContinue(ShipKinematicState state)
        {
            ShipHeading heading = Heading;
            ShipHeading movement = ManeuverHeadingProjection.ResolveCourseHeading(state.Velocity.MillimetersPerSecondX,
                state.Velocity.MillimetersPerSecondY);
            return Math.Abs(state.Heading.ShortestTurnTo(heading)) <= CourseToleranceMillidegrees
                && Math.Abs(movement.ShortestTurnTo(heading)) <= CourseToleranceMillidegrees;
        }

        internal Int128 Remaining(Cursor at, SystemPosition destination)
        {
            (Int128 x, Int128 y) = Delta(at, destination);
            return x * X + y * Y;
        }

        internal Int128 PositionRate(Cursor at) => 2 * (
            ((Int128)at.State.Velocity.MillimetersPerSecondX * PreciseManeuverRemainder.RateScale + at.Remainder.VelocityX) * X
            + ((Int128)at.State.Velocity.MillimetersPerSecondY * PreciseManeuverRemainder.RateScale + at.Remainder.VelocityY) * Y);

        private static (Int128 X, Int128 Y) Delta(Cursor at, SystemPosition goal) => (
            ((Int128)goal.Position.X.Units - at.State.Position.Position.X.Units) * PreciseManeuverRemainder.PositionScale - at.Remainder.PositionX,
            ((Int128)goal.Position.Y.Units - at.State.Position.Position.Y.Units) * PreciseManeuverRemainder.PositionScale - at.Remainder.PositionY);
    }

    private sealed class RouteBuilder(Cursor origin)
    {
        private readonly List<RadialRoutePhase> phases = [];
        private List<AnalyticManeuverSegment> samples = [];
        private ManeuverPhaseKind currentKind;
        private bool withinEnvelope = true;

        internal Cursor At { get; private set; } = origin;

        /// <summary>Retains each curve while coalescing samples into observable motion phases.</summary>
        internal void Append(ManeuverPhaseKind kind, AnalyticManeuverSegment sample)
        {
            if (samples.Count != 0 && kind != currentKind) FinishPhase();
            currentKind = kind;
            if (withinEnvelope)
                withinEnvelope = ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(sample) is null;
            samples.Add(sample);
            At = Cursor.After(sample, sample.EndsAt);
        }

        /// <summary>Publishes a complete route only when all of its committed samples stayed in bounds.</summary>
        internal RadialRoutePlan? Finish()
        {
            if (!withinEnvelope) return null;
            if (samples.Count != 0) FinishPhase();
            return phases.Count == 0 ? null : new RadialRoutePlan(phases.AsReadOnly());
        }

        internal void FinishPhase()
        {
            phases.Add(new RadialRoutePhase(currentKind, samples.AsReadOnly()));
            samples = [];
        }
    }
}
