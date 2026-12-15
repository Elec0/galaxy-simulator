namespace GalaxyCommand.Simulation;

/// <summary>Exact whole-maneuver contact queries with committed resets at original kinematic boundaries.</summary>
public static class ManeuverSweptRangeQuery
{
    /// <summary>
    /// Searches two immutable maneuver plans through their known overlap.
    /// Original kinematic endpoints use committed positions; inserted schedule
    /// events preserve the underlying curve. No schedule or movement is mutated.
    /// </summary>
    public static SweptRangeContact? FindFirstContact(ExecutableBoundedTerminalManeuverPlan first,
        ExecutableBoundedTerminalManeuverPlan second, SimulationTime from, SimulationTime through, ulong rangeUnits)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        return Find(new Trajectory(first), new Trajectory(second), from, through, rangeUnits);
    }

    /// <summary>Searches exact maneuver geometry against a known linear motion without rounding sampled positions.</summary>
    public static SweptRangeContact? FindFirstContact(ExecutableBoundedTerminalManeuverPlan maneuver,
        LocalMotionSegment linear, SimulationTime from, SimulationTime through, ulong rangeUnits)
    {
        ArgumentNullException.ThrowIfNull(maneuver);
        ArgumentNullException.ThrowIfNull(linear);
        return Find(new Trajectory(maneuver), new Trajectory(linear), from, through, rangeUnits);
    }

    /// <summary>Searches a complete maneuver against a fixed position without extrapolating beyond the plan.</summary>
    public static SweptRangeContact? FindFirstContact(ExecutableBoundedTerminalManeuverPlan motion,
        SystemPosition stationary, SimulationTime from, SimulationTime through, ulong rangeUnits)
    {
        ArgumentNullException.ThrowIfNull(motion);
        ArgumentOutOfRangeException.ThrowIfZero(stationary.SystemId.Value);
        return Find(new Trajectory(motion), new Trajectory(stationary, from, through), from, through, rangeUnits);
    }

    internal static SweptRangeContact? FindFirstContact(AnalyticManeuverSegment first,
        AnalyticManeuverSegment second, SimulationTime from, SimulationTime through, ulong range) =>
        Find(new Trajectory(first), new Trajectory(second), from, through, range);

    internal static SweptRangeContact? FindFirstContact(AnalyticManeuverSegment first,
        ExecutableBoundedTerminalManeuverPlan second, SimulationTime from, SimulationTime through, ulong range) =>
        Find(new Trajectory(first), new Trajectory(second), from, through, range);

    internal static SweptRangeContact? FindFirstContact(AnalyticManeuverSegment first,
        LocalMotionSegment second, SimulationTime from, SimulationTime through, ulong range) =>
        Find(new Trajectory(first), new Trajectory(second), from, through, range);

    internal static SweptRangeContact? FindFirstContact(AnalyticManeuverSegment first,
        SystemPosition second, SimulationTime from, SimulationTime through, ulong range) =>
        Find(new Trajectory(first), new Trajectory(second, from, through), from, through, range);

    /// <summary>Separates continuous open-end intervals from exact committed boundary instants.</summary>
    private static SweptRangeContact? Find(Trajectory first, Trajectory second,
        SimulationTime from, SimulationTime through, ulong range)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(through.Milliseconds, from.Milliseconds, nameof(through));
        SimulationTime start = new(Math.Max(from.Milliseconds, Math.Max(first.StartsAt.Milliseconds, second.StartsAt.Milliseconds)));
        SimulationTime end = new(Math.Min(through.Milliseconds, Math.Min(first.EndsAt.Milliseconds, second.EndsAt.Milliseconds)));
        if (end < start) return null;

        var left = new CurveCursor(first, start);
        var right = new CurveCursor(second, start);
        SimulationTime time = start;
        while (true)
        {
            if (InRange(left.InstantAt(time), right.InstantAt(time), time, range))
                return new SweptRangeContact(time, true, time == start);
            if (time == end) return null;

            SimulationTime next = right.Through(left.Through(end));
            SweptRangeContact? contact = InteractionPhaseRangeQuery.Find(left.Curve, right.Curve,
                time, next, range, includeThrough: false);
            if (contact is not null)
            {
                // A fractional contact can round up to a boundary where either trajectory resets.
                left.AdvanceTo(contact.Timestamp);
                right.AdvanceTo(contact.Timestamp);
                return contact with
                {
                    AlreadyInRange = false,
                    InRangeAtTimestamp = InRange(left.InstantAt(contact.Timestamp), right.InstantAt(contact.Timestamp),
                        contact.Timestamp, range),
                };
            }

            time = next;
            left.AdvanceTo(time);
            right.AdvanceTo(time);
        }
    }

    /// <summary>Compares one exact instant without building an interval contact polynomial.</summary>
    private static bool InRange(InteractionPhaseCurve first, InteractionPhaseCurve second, SimulationTime time, ulong range) =>
        first.System == second.System && PreparedInteractionPoint.Capture(first, time)
            .InRange(PreparedInteractionPoint.Capture(second, time), range);

    /// <summary>Streams only the curves overlapping the query, including duplicates at a settle boundary.</summary>
    private struct CurveCursor(Trajectory trajectory, SimulationTime start)
    {
        private readonly Trajectory _trajectory = trajectory;
        private int _index = trajectory.CurveIndexAt(start);
        private InteractionPhaseCurve? _curve;

        internal InteractionPhaseCurve Curve => _curve ??= _trajectory.CurveAt(_index);

        internal InteractionPhaseCurve InstantAt(SimulationTime time) => _trajectory.InstantAt(time, Curve);

        /// <summary>Clips the pair's open interval at this trajectory's next original curve start.</summary>
        internal SimulationTime Through(SimulationTime through)
        {
            if (_index + 1 == _trajectory.CurveCount) return through;
            SimulationTime boundary = _trajectory.CurveStartsAt(_index + 1);
            return boundary < through ? boundary : through;
        }

        /// <summary>Moves monotonically and picks the last curve when more than one starts at the same instant.</summary>
        internal void AdvanceTo(SimulationTime time)
        {
            while (_index + 1 < _trajectory.CurveCount && _trajectory.CurveStartsAt(_index + 1) <= time)
            {
                ++_index;
                _curve = null;
            }
        }
    }

    private readonly struct Trajectory
    {
        private readonly ExecutableBoundedTerminalManeuverPlan? _plan;
        private readonly AnalyticManeuverSegment? _controlled;
        private readonly IReadOnlyList<InteractionPhaseCurve> _curves;
        private readonly bool _retainsFraction;

        internal Trajectory(ExecutableBoundedTerminalManeuverPlan plan)
        {
            _plan = plan;
            _curves = plan.InteractionCurves;
            StartsAt = plan.StartsAt;
            EndsAt = plan.EndsAt;
            _retainsFraction = plan.RadialSampleAt(StartsAt) is not null;
        }

        internal Trajectory(AnalyticManeuverSegment controlled)
        {
            _controlled = controlled;
            _curves = [InteractionPhaseCurve.From(controlled)];
            StartsAt = controlled.StartsAt;
            EndsAt = controlled.EndsAt;
        }

        internal Trajectory(LocalMotionSegment linear)
        {
            _curves = [InteractionPhaseCurve.From(linear)];
            StartsAt = linear.DepartedAt;
            EndsAt = linear.ArrivesAt;
        }

        internal Trajectory(SystemPosition position, SimulationTime start, SimulationTime end)
        {
            _curves = [InteractionPhaseCurve.Fixed(position, start, end)];
            StartsAt = start;
            EndsAt = end;
        }

        internal SimulationTime StartsAt { get; }
        internal SimulationTime EndsAt { get; }
        internal int CurveCount => _curves.Count;

        internal SimulationTime CurveStartsAt(int index) => _plan?.InteractionCurveStartsAt(index) ?? StartsAt;

        internal InteractionPhaseCurve CurveAt(int index) => _curves[index];

        /// <summary>Locates the active curve by timestamps without constructing preceding geometry.</summary>
        internal int CurveIndexAt(SimulationTime time)
        {
            int first = 0;
            int last = _curves.Count - 1;
            while (first < last)
            {
                int middle = first + (last - first + 1) / 2;
                if (CurveStartsAt(middle) <= time) first = middle;
                else last = middle - 1;
            }
            return first;
        }

        /// <summary>Uses exact geometry at continuous radial joins and published positions at terminal settle.</summary>
        internal InteractionPhaseCurve InstantAt(SimulationTime time, InteractionPhaseCurve curve) =>
            _plan is not null && (time == EndsAt || !_retainsFraction && time == curve.StartsAt)
                ? InteractionPhaseCurve.Fixed(_plan.StateAt(time).Position, time, time)
                : _controlled is { StartRemainder: null } && time == EndsAt
                    ? InteractionPhaseCurve.Fixed(_controlled.StateAt(time).Position, time, time)
                    : curve;
    }
}
