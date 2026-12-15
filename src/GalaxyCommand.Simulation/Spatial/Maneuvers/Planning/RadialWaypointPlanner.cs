namespace GalaxyCommand.Simulation;

/// <summary>Plans non-stopping corners with radial drag accounted for in the available thrust.</summary>
internal static class RadialWaypointPlanner
{
    private const ulong MaximumCornerHalfMilliseconds = 86_400_000;
    private const int MaximumRecoverySamples = 2_400;

    /// <summary>Finds a continuous trajectory with a moving boundary at each intermediate destination.</summary>
    internal static bool TryPlan(SimulationTime startsAt, ShipKinematicState start, PreciseManeuverRemainder remainder,
        IReadOnlyList<SystemPosition> destinations, ShipHeading? finalHeading, EffectiveShipManeuverCapability capability,
        out RadialRoutePlan? plan, out IReadOnlyList<SimulationTime> waypointTimes)
    {
        plan = null;
        waypointTimes = [];
        if (destinations.Count < 2 || destinations.Any(point => point.SystemId != start.Position.SystemId))
            return false;

        RadialFlightCapability radial = RadialFlightCapability.From(capability);
        ulong allDirections = Math.Min(Math.Min(radial.Forward, radial.Reverse), Math.Min(radial.Left, radial.Right));
        ulong cornerSpeed = radial.Drag.EquilibriumSpeed(allDirections / 2) / 2;
        if (cornerSpeed == 0) return false;

        var phases = new List<RadialRoutePhase>();
        var crossings = new List<SimulationTime>();
        SimulationTime time = startsAt;
        ShipKinematicState state = start;
        for (int index = 0; index < destinations.Count - 1; index++)
        {
            SystemPosition waypoint = destinations[index];
            SystemPosition outgoing = destinations[index + 1];
            if (waypoint == outgoing) return false;
            (ShipHeading heading, ShipVelocity velocity) = Outgoing(courseSpeed: cornerSpeed, allDirections, waypoint, outgoing);
            if (FindApproach(time, state, remainder, waypoint, outgoing, capability, radial, allDirections, cornerSpeed)
                is { } approach)
            {
                phases.AddRange(approach);
            }
            else
            {
                if (!TryReduceCornerSpeed(ref time, ref state, ref remainder, radial, allDirections, cornerSpeed, phases)
                    || !TryTrackEndpoint(time, state, remainder, waypoint, heading, velocity, capability.TurnRate,
                        radial.Drag, allDirections, out IReadOnlyList<AnalyticManeuverSegment> samples)) return false;
                phases.Add(new(ManeuverPhaseKind.Accelerate, samples));
            }

            IReadOnlyList<AnalyticManeuverSegment> approachSamples = phases[^1].Samples;
            time = approachSamples[^1].EndsAt;
            (state, remainder) = approachSamples[^1].EvaluatePrecise(time);
            crossings.Add(time);
        }

        if (!RadialRoutePlanner.TryPlan(time, state, remainder, destinations[^1], finalHeading, capability,
                out RadialRoutePlan? terminal) || terminal is null)
            return false;

        phases.AddRange(terminal.Phases);
        plan = new RadialRoutePlan(phases);
        waypointTimes = crossings;
        return true;
    }

    /// <summary>Uses ordinary or cruise propulsion inbound and reserves only the final brake distance for cornering.</summary>
    private static IReadOnlyList<RadialRoutePhase>? FindApproach(SimulationTime time, ShipKinematicState state,
        PreciseManeuverRemainder remainder, SystemPosition waypoint, SystemPosition outgoing,
        EffectiveShipManeuverCapability capability, RadialFlightCapability radial, ulong allDirections, ulong cornerSpeed)
    {
        long dx = waypoint.Position.X.Units - state.Position.Position.X.Units;
        long dy = waypoint.Position.Y.Units - state.Position.Position.Y.Units;
        ulong distance = ManeuverVector.SpeedMagnitude(new ShipVelocity(dx, dy));
        ulong nominalCornerSpeed = cornerSpeed / 3;
        if (distance < 4 || nominalCornerSpeed == 0) return null;

        // The straight approach aims before the waypoint. Its reserve accounts for braking
        // with side thrusters while turning instead of relying on the full reverse limit.
        ulong dragAtJoin = radial.Drag.DragRateAt(nominalCornerSpeed);
        if (dragAtJoin >= allDirections) return null;

        UInt128 brakingScale = (UInt128)nominalCornerSpeed * nominalCornerSpeed / 2_000;
        UInt128 cornerBrakingDistance = brakingScale / (allDirections - dragAtJoin);
        UInt128 straightBrakingDistance = brakingScale / ((UInt128)radial.Reverse + dragAtJoin);
        ulong reserve = (ulong)UInt128.Min(distance / 4,
            UInt128.Max(1, cornerBrakingDistance - UInt128.Min(cornerBrakingDistance, straightBrakingDistance)));
        ulong extendedReserve = (ulong)UInt128.Min(distance / 4, UInt128.Max(reserve, brakingScale / allDirections));
        return FindApproachWithReserve(time, state, remainder, waypoint, outgoing, capability, radial, allDirections,
                cornerSpeed, dx, dy, distance, reserve)
            ?? (extendedReserve == reserve ? null : FindApproachWithReserve(time, state, remainder, waypoint, outgoing,
                capability, radial, allDirections, cornerSpeed, dx, dy, distance, extendedReserve));
    }

    /// <summary>Compares short force-feasible joins from the late braking samples of one staging approach.</summary>
    private static IReadOnlyList<RadialRoutePhase>? FindApproachWithReserve(SimulationTime time, ShipKinematicState state,
        PreciseManeuverRemainder remainder, SystemPosition waypoint, SystemPosition outgoing,
        EffectiveShipManeuverCapability capability, RadialFlightCapability radial, ulong allDirections, ulong cornerSpeed,
        long dx, long dy, ulong distance, ulong reserve)
    {
        var staging = new SystemPosition(waypoint.SystemId, new SpatialPosition(
            new SpatialCoordinate(waypoint.Position.X.Units - (long)ManeuverKinematics.RoundSignedRatio((Int128)dx * reserve, distance)),
            new SpatialCoordinate(waypoint.Position.Y.Units - (long)ManeuverKinematics.RoundSignedRatio((Int128)dy * reserve, distance))));
        if (!RadialRoutePlanner.TryPlan(time, state, remainder, staging, null, capability, out RadialRoutePlan? inbound))
            return null;

        ShipHeading incoming = ManeuverHeadingProjection.ResolveCourseHeading(dx, dy);
        CornerJoin? best = null;
        ulong upperSpeed = cornerSpeed / 2;
        ulong lowerSpeed = cornerSpeed / 6;
        ulong step = Math.Max(1, (upperSpeed - lowerSpeed) / 4);
        for (int phaseIndex = 0; phaseIndex < inbound.Phases.Count; phaseIndex++)
        {
            RadialRoutePhase phase = inbound.Phases[phaseIndex];
            if (phase.Kind != ManeuverPhaseKind.ActiveBrake) continue;

            for (int sampleIndex = 0; sampleIndex < phase.Samples.Count; sampleIndex++)
            {
                AnalyticManeuverSegment sample = phase.Samples[sampleIndex];
                ulong before = ManeuverVector.SpeedMagnitude(sample.Start.Velocity);
                if (before <= lowerSpeed || Math.Abs(sample.Start.Heading.ShortestTurnTo(incoming)) > 1_000) continue;

                (ShipKinematicState join, PreciseManeuverRemainder fraction) = sample.EvaluatePrecise(sample.EndsAt);
                ulong after = ManeuverVector.SpeedMagnitude(join.Velocity);
                if (after == 0 || !CrossedTrialSpeed(before, after, lowerSpeed, upperSpeed, step)) continue;

                IReadOnlyList<AnalyticManeuverSegment>? corner = FindCorner(sample.EndsAt, join, fraction, waypoint,
                    outgoing, capability.TurnRate, radial, allDirections, after);
                if (corner is null) continue;

                ulong outlet = ManeuverVector.SpeedMagnitude(corner[^1].StateAt(corner[^1].EndsAt).Velocity);
                // Credit the velocity carried into the outgoing leg by the time ordinary thrust would take to reach it.
                Int128 score = (Int128)corner[^1].EndsAt.Milliseconds - (Int128)outlet * 1_000 / radial.Forward;
                if (best is null || score < best.Score) best = new CornerJoin(phaseIndex, sampleIndex, corner, score);
            }
        }

        if (best is null) return null;
        RadialRoutePhase cut = inbound.Phases[best.PhaseIndex];
        return [.. inbound.Phases.Take(best.PhaseIndex),
            new RadialRoutePhase(cut.Kind, cut.Samples.Take(best.SampleIndex + 1).ToArray()),
            new RadialRoutePhase(ManeuverPhaseKind.Accelerate, best.Samples)];
    }

    /// <summary>Checks a fixed set of join speeds without running an endpoint search for every integration sample.</summary>
    private static bool CrossedTrialSpeed(ulong before, ulong after, ulong lower, ulong upper, ulong step)
    {
        if (after > upper || before <= after) return false;

        for (ulong trial = lower; trial <= upper; trial += step)
            if (before > trial && after <= trial) return true;

        return false;
    }

    /// <summary>Bounds the turn to the time needed to travel twice the remaining corner distance at the inbound speed.</summary>
    private static IReadOnlyList<AnalyticManeuverSegment>? FindCorner(SimulationTime time, ShipKinematicState start,
        PreciseManeuverRemainder remainder, SystemPosition waypoint, SystemPosition outgoing, ManeuverTurnRate turnRate,
        RadialFlightCapability radial, ulong allDirections, ulong inboundSpeed)
    {
        long dx = waypoint.Position.X.Units - start.Position.Position.X.Units;
        long dy = waypoint.Position.Y.Units - start.Position.Position.Y.Units;
        ulong distance = ManeuverVector.SpeedMagnitude(new ShipVelocity(dx, dy));
        ulong maximumHalf = (ulong)UInt128.Min(MaximumCornerHalfMilliseconds, (UInt128)distance * 1_000_000 / inboundSpeed);
        (ShipHeading heading, ShipVelocity velocity) = Outgoing(inboundSpeed / 2, allDirections, waypoint, outgoing);
        return velocity != ShipVelocity.Zero && TryTrackEndpoint(time, start, remainder, waypoint, heading, velocity,
            turnRate, radial.Drag, allDirections, maximumHalf, out IReadOnlyList<AnalyticManeuverSegment> corner)
            ? corner : null;
    }

    /// <summary>Reduces inherited speed only when the direct precision-corner fallback needs that smaller envelope.</summary>
    private static bool TryReduceCornerSpeed(ref SimulationTime time, ref ShipKinematicState state,
        ref PreciseManeuverRemainder remainder, RadialFlightCapability radial, ulong allDirections, ulong cornerSpeed,
        List<RadialRoutePhase> phases)
    {
        var brake = new List<AnalyticManeuverSegment>();
        while (ManeuverVector.SpeedMagnitude(state.Velocity) > cornerSpeed)
        {
            if (brake.Count == MaximumRecoverySamples) return false;
            AnalyticManeuverSegment sample = ThrustAndDragMotion.PlanBrakeInterval(time,
                ManualFlightMotion.SampleDuration, state, remainder, radial.Drag, allDirections, ShipAngularRate.Zero);
            if (ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(sample) is not null) return false;
            brake.Add(sample);
            time = sample.EndsAt;
            (state, remainder) = sample.EvaluatePrecise(time);
        }
        if (brake.Count > 0) phases.Add(new(ManeuverPhaseKind.ActiveBrake, brake));
        return true;
    }

    private sealed record CornerJoin(int PhaseIndex, int SampleIndex, IReadOnlyList<AnalyticManeuverSegment> Samples, Int128 Score);

    /// <summary>Reserves enough outgoing distance for the terminal planner to slow the ship.</summary>
    private static (ShipHeading, ShipVelocity) Outgoing(ulong courseSpeed, ulong brake, SystemPosition waypoint,
        SystemPosition outgoing)
    {
        long dx = outgoing.Position.X.Units - waypoint.Position.X.Units;
        long dy = outgoing.Position.Y.Units - waypoint.Position.Y.Units;
        UInt128 distance = (UInt128)ManeuverVector.SpeedMagnitude(new ShipVelocity(dx, dy)) * 1_000;
        ulong speed = Math.Min(courseSpeed, ManeuverVector.IntegerSquareRoot(distance * brake));
        ShipHeading heading = ManeuverHeadingProjection.ResolveCourseHeading(dx, dy);
        return (heading, ManeuverHeadingProjection.ProjectForwardVelocity(heading, new ManeuverSpeed(speed)));
    }

    /// <summary>Searches for a bounded two-part curve whose net acceleration leaves room to counter drag.</summary>
    internal static bool TryTrackEndpoint(SimulationTime time, ShipKinematicState start, PreciseManeuverRemainder remainder,
        SystemPosition waypoint, ShipHeading course, ShipVelocity velocity, ManeuverTurnRate turnRate,
        RadialDragProfile drag, ulong allDirections, out IReadOnlyList<AnalyticManeuverSegment> samples) =>
        TryTrackEndpoint(time, start, remainder, waypoint, course, velocity, turnRate, drag, allDirections,
            MaximumCornerHalfMilliseconds, out samples);

    /// <summary>Searches only durations that keep the precision curve within its local approach budget.</summary>
    private static bool TryTrackEndpoint(SimulationTime time, ShipKinematicState start, PreciseManeuverRemainder remainder,
        SystemPosition waypoint, ShipHeading course, ShipVelocity velocity, ManeuverTurnRate turnRate,
        RadialDragProfile drag, ulong allDirections, ulong maximumHalf, out IReadOnlyList<AnalyticManeuverSegment> samples)
    {
        samples = [];
        ulong limit = Math.Min(maximumHalf, (ulong.MaxValue - time.Milliseconds) / 2);
        if (limit == 0) return false;

        bool Build(ulong half, out IReadOnlyList<AnalyticManeuverSegment> result) =>
            TryBuildCorner(time, start, remainder, waypoint, course, velocity, turnRate, drag, allDirections, half, out result);

        ulong rejected = 0;
        ulong accepted = 1;
        while (!Build(accepted, out samples))
        {
            if (accepted == limit) return false;
            rejected = accepted;
            accepted = Math.Min(limit, accepted * 2);
        }

        while (accepted - rejected > 1)
        {
            ulong middle = rejected + (accepted - rejected) / 2;
            if (Build(middle, out IReadOnlyList<AnalyticManeuverSegment> shorter))
            {
                accepted = middle;
                samples = shorter;
            }
            else rejected = middle;
        }
        return true;
    }

    /// <summary>Solves exact endpoint equations and admits only force-feasible, swept-safe geometry.</summary>
    private static bool TryBuildCorner(SimulationTime time, ShipKinematicState start, PreciseManeuverRemainder remainder,
        SystemPosition waypoint, ShipHeading course, ShipVelocity velocity, ManeuverTurnRate turnRate,
        RadialDragProfile drag, ulong allDirections, ulong half, out IReadOnlyList<AnalyticManeuverSegment> samples)
    {
        samples = [];
        Int128 headingChange = (Int128)start.Heading.ShortestTurnTo(course) * PreciseManeuverRemainder.RateScale
            - remainder.Heading;
        ulong duration = 2 * half;
        if ((UInt128)Int128.Abs(headingChange) > (UInt128)turnRate.MillidegreesPerSecond * duration)
            return false;

        UInt128 denominator = (UInt128)2 * half * half;
        Int128 dx = Displacement(start.Position.Position.X, waypoint.Position.X, remainder.PositionX);
        Int128 dy = Displacement(start.Position.Position.Y, waypoint.Position.Y, remainder.PositionY);
        Int128 vx = ExactVelocity(start.Velocity.MillimetersPerSecondX, remainder.VelocityX);
        Int128 vy = ExactVelocity(start.Velocity.MillimetersPerSecondY, remainder.VelocityY);
        Int128 tx = ExactVelocity(velocity.MillimetersPerSecondX, 0);
        Int128 ty = ExactVelocity(velocity.MillimetersPerSecondY, 0);
        Rate turn = Rate.From(headingChange, duration, duration, offset: 0);
        Rate firstX = Rate.From(dx - (3 * vx + tx) * half, denominator, half, offset: 0);
        Rate firstY = Rate.From(dy - (3 * vy + ty) * half, denominator, half, offset: 0);
        Rate lastX = Rate.From(-dx + (vx + 3 * tx) * half, denominator, half, offset: half);
        Rate lastY = Rate.From(-dy + (vy + 3 * ty) * half, denominator, half, offset: half);
        if (firstX.Exceeds(allDirections) || firstY.Exceeds(allDirections)
            || lastX.Exceeds(allDirections) || lastY.Exceeds(allDirections)) return false;

        ulong[] ends = new[] { half, duration, turn.Start, turn.End, firstX.Start, firstX.End,
                firstY.Start, firstY.End, lastX.Start, lastX.End, lastY.Start, lastY.End }
            .Where(static value => value > 0).Distinct().Order().ToArray();
        var result = new List<AnalyticManeuverSegment>(ends.Length);
        ShipKinematicState state = start;
        ulong offset = 0;
        foreach (ulong end in ends)
        {
            Rate x = offset < half ? firstX : lastX;
            Rate y = offset < half ? firstY : lastY;
            var segment = new AnalyticManeuverSegment(new(time.Milliseconds + offset), new(time.Milliseconds + end),
                state, new(x.At(offset), y.At(offset)), new(turn.At(offset))) { StartRemainder = remainder };
            if (!ThrustAndDragMotion.CanTrackAcceleration(segment, drag, allDirections)
                || ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(segment) is not null) return false;
            (state, remainder) = segment.EvaluatePrecise(segment.EndsAt);
            result.Add(segment);
            offset = end;
        }

        if (!ManeuverArrival.IsFlyThroughWaypointReached(state, waypoint) || state.Velocity != velocity
            || state.Heading != course) return false;
        samples = result;
        return true;
    }

    private static Int128 Displacement(SpatialCoordinate from, SpatialCoordinate to, long fraction) =>
        ((Int128)to.Units - from.Units) * PreciseManeuverRemainder.PositionScale - fraction;

    private static Int128 ExactVelocity(long velocity, long fraction) =>
        (Int128)velocity * PreciseManeuverRemainder.RateScale + fraction;

    /// <summary>Represents a fractional rate by a centered pulse one fixed-point unit above the base rate.</summary>
    private readonly record struct Rate(Int128 Base, ulong Start, ulong End)
    {
        /// <summary>Keeps the integrated rate and its displacement moment stable even on long legs.</summary>
        internal static Rate From(Int128 numerator, UInt128 denominator, ulong duration, ulong offset)
        {
            Int128 divisor = (Int128)denominator;
            Int128 floor = numerator / divisor;
            Int128 fraction = numerator % divisor;
            if (fraction < 0)
            {
                floor--;
                fraction += divisor;
            }
            ulong extra = (ulong)ManeuverKinematics.RoundSignedRatio(fraction * duration, denominator);
            ulong start = offset + (duration - extra) / 2;
            return new(floor, start, start + extra);
        }

        internal bool Exceeds(ulong limit) => Int128.Abs(Base) > limit || End > Start && Int128.Abs(Base + 1) > limit;

        internal long At(ulong time) => checked((long)(time >= Start && time < End ? Base + 1 : Base));
    }
}
