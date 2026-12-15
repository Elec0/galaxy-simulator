namespace GalaxyCommand.Simulation;

/// <summary>
/// Read-only execution view over one concrete bounded terminal selection.
/// It preserves the selected plan's exact analytic schedule and evaluator.
/// </summary>
public sealed partial class ExecutableBoundedTerminalManeuverPlan
{
    private readonly Func<SimulationTime, ShipKinematicState> stateAt;
    private readonly ExecutableManeuverPayload payload;
    private readonly RadialCoastWindow? radialCoast;
    private readonly RadialRouteSchedule? radialRoute;

    /// <summary>
    /// Freezes one complete phase projection and rejects gaps, overlap, or
    /// endpoints that diverge from the wrapped analytic plan.
    /// </summary>
    private ExecutableBoundedTerminalManeuverPlan(
        BoundedTerminalPlanKind kind,
        SimulationTime startsAt,
        SimulationTime endsAt,
        Func<SimulationTime, ShipKinematicState> stateAt,
        ExecutableManeuverPayload payload,
        IEnumerable<ManeuverScheduledPhase> phases,
        IEnumerable<InteractionPhaseCurve> interactionCurves,
        RadialCoastWindow? radialCoast = null,
        RadialRouteSchedule? radialRoute = null)
    {
        Kind = kind;
        StartsAt = startsAt;
        EndsAt = endsAt;
        this.stateAt = stateAt;
        this.payload = payload;
        this.radialCoast = radialCoast;
        this.radialRoute = radialRoute;
        ManeuverScheduledPhase[] phaseArray = phases.ToArray();
        if (phaseArray.Length == 0
            || phaseArray[0].StartsAt != startsAt
            || phaseArray[^1].EndsAt != endsAt
            || phaseArray.Zip(
                    phaseArray.Skip(1),
                    static (previous, next) =>
                        previous.EndsAt == next.StartsAt)
                .Any(static contiguous => !contiguous))
        {
            throw new InvalidOperationException(
                "An executable maneuver requires a complete contiguous phase schedule.");
        }

        Phases = Array.AsReadOnly(phaseArray);
        if (interactionCurves is SampledInteractionCurves sampled)
        {
            // The immutable radial schedule already proved contiguity before exposing its derived geometry.
            if (sampled.Count == 0 || sampled.StartsAt(0) != startsAt || sampled.EndsAt(sampled.Count - 1) != endsAt)
                throw new InvalidOperationException("Interaction curves must cover the complete original kinematic plan.");
            InteractionCurves = sampled;
        }
        else
        {
            InteractionPhaseCurve[] curves = interactionCurves.ToArray();
            if (curves.Length == 0 || curves[0].StartsAt != startsAt || curves[^1].EndsAt != endsAt ||
                curves.Zip(curves.Skip(1), static (previous, next) => previous.EndsAt != next.StartsAt).Any(static gap => gap))
                throw new InvalidOperationException("Interaction curves must cover the complete original kinematic plan.");
            InteractionCurves = Array.AsReadOnly(curves);
        }
    }

    public BoundedTerminalPlanKind Kind { get; }

    public SimulationTime StartsAt { get; }

    public SimulationTime EndsAt { get; }

    public IReadOnlyList<ManeuverScheduledPhase> Phases { get; }

    /// <summary>Original immutable geometry, independent of inserted observable schedule boundaries.</summary>
    internal IReadOnlyList<InteractionPhaseCurve> InteractionCurves { get; }

    internal SimulationTime InteractionCurveStartsAt(int index) => InteractionCurves is SampledInteractionCurves sampled
        ? sampled.StartsAt(index) : InteractionCurves[index].StartsAt;

    internal SimulationTime InteractionCurveEndsAt(int index) => InteractionCurves is SampledInteractionCurves sampled
        ? sampled.EndsAt(index) : InteractionCurves[index].EndsAt;

    /// <summary>Locates the first curve with remaining duration after the timestamp, without expanding its polynomial.</summary>
    internal int FirstInteractionCurveEndingAfter(SimulationTime time)
    {
        int first = 0;
        int last = InteractionCurves.Count;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (InteractionCurveEndsAt(middle) <= time) first = middle + 1;
            else last = middle;
        }
        return first;
    }

    /// <summary>Looks ahead only through the known scheduled phase, including its internal geometry samples.</summary>
    internal IEnumerable<InteractionPhaseCurve> CurrentPhaseCurves(SimulationTime now, SimulationTime through)
    {
        ManeuverScheduledPhase phase = Phases.FirstOrDefault(item => item.StartsAt <= now && item.EndsAt > now);
        SimulationTime end = through < phase.EndsAt ? through : phase.EndsAt;
        if (end <= now) yield break;

        for (int index = FirstInteractionCurveEndingAfter(now); index < InteractionCurves.Count; index++)
        {
            if (InteractionCurveStartsAt(index) >= end) yield break;
            yield return InteractionCurves[index];
        }
    }

    internal static ExecutableBoundedTerminalManeuverPlan TerminalSettle(
        SimulationTime at,
        ShipKinematicState settled) =>
        new(
            BoundedTerminalPlanKind.TerminalSettle,
            at,
            at,
            _ => settled,
            new ExecutableManeuverPayload.TerminalSettle(at, settled),
            ManeuverPhaseSchedules.TerminalSettle(at),
            [InteractionPhaseCurve.Fixed(settled.Position, at, at)]);

    /// <summary>
    /// Adapts orderless passive drift into the shared analytic scheduler so a
    /// cancelled ship keeps moving until drag brings it to rest.
    /// </summary>
    internal static ExecutableBoundedTerminalManeuverPlan FromPassiveDrag(
        DecelerationManeuverSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (segment.Kind != ManeuverDecelerationKind.PassiveDrag)
        {
            throw new ArgumentException(
                "An orderless drift plan requires passive drag.",
                nameof(segment));
        }

        return new ExecutableBoundedTerminalManeuverPlan(
            BoundedTerminalPlanKind.PassiveDrag,
            segment.StartsAt,
            segment.EndsAt,
            segment.StateAt,
            new ExecutableManeuverPayload.PassiveDrag(segment),
            [
                new ManeuverScheduledPhase(
                    ManeuverPhaseKind.CoastUnderPassiveDrag,
                    segment.StartsAt,
                    segment.EndsAt),
            ],
            [InteractionPhaseCurve.From(segment)]);
    }

    /// <summary>Schedules one coast boundary while retaining the authoritative sample geometry for range queries.</summary>
    internal static ExecutableBoundedTerminalManeuverPlan FromRadialCoast(ExecutableManeuverPayload.RadialCoast selected)
    {
        RadialCoastWindow window = RadialCoastWindow.Sample(selected);
        return new ExecutableBoundedTerminalManeuverPlan(BoundedTerminalPlanKind.PassiveDrag,
            selected.StartsAt, window.EndsAt, window.StateAt, selected,
            [new ManeuverScheduledPhase(ManeuverPhaseKind.CoastUnderPassiveDrag, selected.StartsAt, window.EndsAt)],
            window.Curves, window);
    }

    /// <summary>Starts the next coast window at the same exact state if this forecast stopped before the ship did.</summary>
    internal ExecutableManeuverPayload.RadialCoast? RadialCoastContinuation() =>
        payload is ExecutableManeuverPayload.RadialCoast selected && radialCoast is { Settled: false } window
            ? selected with { StartsAt = EndsAt, Start = window.StateAt(EndsAt), Remainder = window.EndRemainder }
            : null;

    /// <summary>Preserves the exact fractional state when a controller takes over a radial maneuver.</summary>
    internal AnalyticManeuverSegment? RadialSampleAt(SimulationTime time) => radialCoast?.SampleAt(time) ?? radialRoute?.SampleAt(time);

    /// <summary>Retains the selected live geometry and saves only the rates needed to reproduce it.</summary>
    internal static ExecutableBoundedTerminalManeuverPlan FromRadialRoute(RadialRoutePlan plan,
        SystemPosition destination, ShipHeading? requestedHeading)
    {
        RadialRouteSchedule route = RadialRouteSchedule.Bind(plan);
        AnalyticManeuverSegment first = plan.Phases[0].Samples[0];
        var selected = new ExecutableManeuverPayload.RadialRoute(plan.StartsAt, plan.Start,
            first.StartRemainder ?? default, destination, requestedHeading, route.CheckpointPhases);
        return FromRadialRoute(selected, route);
    }

    /// <summary>Reconstitutes selected rate instructions without selecting or retuning the route.</summary>
    internal static ExecutableBoundedTerminalManeuverPlan FromRadialRoute(ExecutableManeuverPayload.RadialRoute selected)
    {
        RadialRouteSchedule route = RadialRouteSchedule.Bind(selected);
        return FromRadialRoute(selected with { Phases = route.CheckpointPhases }, route);
    }

    private static ExecutableBoundedTerminalManeuverPlan FromRadialRoute(ExecutableManeuverPayload.RadialRoute selected,
        RadialRouteSchedule route) =>
        new(BoundedTerminalPlanKind.RadialRoute,
            selected.StartsAt, route.EndsAt, route.StateAt, selected, route.Phases, route.Curves, radialRoute: route);

    internal static ExecutableBoundedTerminalManeuverPlan From(
        StationaryTurnManeuverPlan plan) =>
        new(
            BoundedTerminalPlanKind.StationaryTurn,
            plan.StartsAt,
            plan.EndsAt,
            plan.StateAt,
            new ExecutableManeuverPayload.Turn(plan),
            ManeuverPhaseSchedules.From(plan),
            ManeuverInteractionCurves.From(plan));

    /// <summary>
    /// Adapts the selected complete directional candidate and rejects any
    /// selection that lost its sole executable payload.
    /// </summary>
    internal static ExecutableBoundedTerminalManeuverPlan From(
        StationaryDirectionalPlanSelection selection)
    {
        StationaryDirectionalManeuverPlan plan = selection.CompletePlan
            ?? throw InvalidPayload(selection.Kind);
        return new(
            BoundedTerminalPlanKind.StationaryDirectional,
            plan.StartsAt,
            plan.EndsAt,
            plan.StateAt,
            new ExecutableManeuverPayload.Directional(plan),
            ManeuverPhaseSchedules.From(selection),
            ManeuverInteractionCurves.From(plan));
    }

    internal static ExecutableBoundedTerminalManeuverPlan From(
        MovingAlignedTerminalManeuverPlan plan) =>
        new(
            BoundedTerminalPlanKind.MovingAlignedTerminal,
            plan.StartsAt,
            plan.EndsAt,
            plan.StateAt,
            new ExecutableManeuverPayload.MovingAligned(plan),
            ManeuverPhaseSchedules.From(plan),
            ManeuverInteractionCurves.From(plan));

    internal static ExecutableBoundedTerminalManeuverPlan From(
        CruiseTerminalManeuverPlan plan) =>
        new(
            BoundedTerminalPlanKind.CruiseTerminal,
            plan.StartsAt,
            plan.EndsAt,
            plan.StateAt,
            new ExecutableManeuverPayload.Cruise(plan),
            ManeuverPhaseSchedules.From(plan),
            ManeuverInteractionCurves.From(plan));

    internal static ExecutableBoundedTerminalManeuverPlan From(
        ForcedCruiseDropoutTerminalManeuverPlan plan) =>
        new(
            BoundedTerminalPlanKind.ForcedCruiseDropoutTerminal,
            plan.StartsAt,
            plan.EndsAt,
            plan.StateAt,
            new ExecutableManeuverPayload.ForcedDropout(plan.Destination, plan.RequestedHeading, plan.DropoutPhase, plan.ContinuationPlan.CaptureCheckpoint()),
            ManeuverPhaseSchedules.From(plan),
            ManeuverInteractionCurves.From(plan));

    internal static ExecutableBoundedTerminalManeuverPlan From(
        BrakeThenStationaryDirectionalManeuverPlan plan) =>
        new(
            BoundedTerminalPlanKind.BrakeThenStationaryDirectional,
            plan.StartsAt,
            plan.EndsAt,
            plan.StateAt,
            new ExecutableManeuverPayload.BrakeThenDirectional(plan),
            ManeuverPhaseSchedules.From(plan),
            ManeuverInteractionCurves.From(plan));

    /// <summary>Preserves simultaneous rotation/translation and the directly selected continuation as one authoritative plan.</summary>
    internal static ExecutableBoundedTerminalManeuverPlan From(MovingCourseTurnManeuverPlan plan) =>
        new(BoundedTerminalPlanKind.MovingCourseTurn, plan.StartsAt, plan.EndsAt, plan.StateAt,
            new ExecutableManeuverPayload.MovingCourseTurn(plan.Destination, plan.RequestedHeading, plan.CourseTurn,
                plan.CruiseDropoutPhase, plan.BrakingPhase, plan.ContinuationPlan.CaptureCheckpoint()),
            ManeuverPhaseSchedules.From(plan), ManeuverInteractionCurves.From(plan));

    internal static ExecutableBoundedTerminalManeuverPlan From(
        ReducedThrustTerminalManeuverPlan plan) =>
        new(
            BoundedTerminalPlanKind.ReducedThrustTerminal,
            plan.StartsAt,
            plan.EndsAt,
            plan.StateAt,
            new ExecutableManeuverPayload.ReducedThrust(plan),
            ManeuverPhaseSchedules.From(plan),
            ManeuverInteractionCurves.From(plan));

    /// <summary>
    /// Creates one execution view over prevalidated corner-transition segments
    /// followed by a complete terminal plan. Every segment boundary remains
    /// observable so waypoint facts and checkpoint cursors stay deterministic.
    /// </summary>
    internal static ExecutableBoundedTerminalManeuverPlan WaypointRoute(
        IReadOnlyList<AnalyticManeuverSegment> transitions,
        ExecutableBoundedTerminalManeuverPlan terminalPlan)
    {
        ArgumentNullException.ThrowIfNull(transitions);
        ArgumentNullException.ThrowIfNull(terminalPlan);
        // Freeze the evaluator's input as well as the geometry projection so
        // later caller edits cannot alter an already-captured read view.
        transitions = Array.AsReadOnly(transitions.ToArray());
        if (transitions.Count == 0
            || transitions[^1].EndsAt != terminalPlan.StartsAt
            || transitions[^1].StateAt(transitions[^1].EndsAt)
                != terminalPlan.StateAt(terminalPlan.StartsAt))
        {
            throw new ArgumentException(
                "Waypoint transitions must join the terminal plan at one exact state and timestamp.",
                nameof(transitions));
        }

        ManeuverScheduledPhase[] transitionPhases = transitions
            .Select(static segment => new ManeuverScheduledPhase(
                ManeuverPhaseKind.Accelerate,
                segment.StartsAt,
                segment.EndsAt))
            .ToArray();
        ManeuverScheduledPhase[] phases = transitionPhases
            .Concat(terminalPlan.Phases)
            .ToArray();
        return new ExecutableBoundedTerminalManeuverPlan(
            BoundedTerminalPlanKind.WaypointRoute,
            transitions[0].StartsAt,
            terminalPlan.EndsAt,
            time => StateAtWaypointRoute(transitions, terminalPlan, time),
            new ExecutableManeuverPayload.WaypointRoute(transitions, terminalPlan.CaptureCheckpoint()),
            phases,
            transitions.Select(InteractionPhaseCurve.From).Concat(terminalPlan.InteractionCurves));
    }

    /// <summary>
    /// Adapts the sole concrete aligned payload and rejects a broken union
    /// invariant rather than publishing a schedule with missing behavior.
    /// </summary>
    internal static ExecutableBoundedTerminalManeuverPlan From(
        AlignedSubCruisePlanSelection selection) =>
        selection switch
        {
            {
                Kind: AlignedSubCruisePlanKind.ImmediateBraking,
                ImmediateBrakingPlan: { } plan,
            } => new(
                BoundedTerminalPlanKind.AlignedSubCruise,
                plan.StartsAt,
                plan.EndsAt,
                plan.StateAt,
                new ExecutableManeuverPayload.ImmediateBraking(plan),
                ManeuverPhaseSchedules.From(selection),
                ManeuverInteractionCurves.From(selection)),
            {
                Kind: AlignedSubCruisePlanKind.Triangular,
                TriangularPlan: { } plan,
            } => new(
                BoundedTerminalPlanKind.AlignedSubCruise,
                plan.StartsAt,
                plan.EndsAt,
                plan.StateAt,
                new ExecutableManeuverPayload.Triangular(plan),
                ManeuverPhaseSchedules.From(selection),
                ManeuverInteractionCurves.From(selection)),
            {
                Kind: AlignedSubCruisePlanKind.CappedSpeed,
                CappedSpeedPlan: { } plan,
            } => new(
                BoundedTerminalPlanKind.AlignedSubCruise,
                plan.StartsAt,
                plan.EndsAt,
                plan.StateAt,
                new ExecutableManeuverPayload.CappedSpeed(plan),
                ManeuverPhaseSchedules.From(selection),
                ManeuverInteractionCurves.From(selection)),
            _ => throw InvalidPayload(selection.Kind),
        };

    /// <summary>
    /// Evaluates the selected analytic schedule at an inclusive timestamp.
    /// Times outside the complete schedule reject before payload dispatch.
    /// </summary>
    public ShipKinematicState StateAt(SimulationTime time)
    {
        if (time < StartsAt || time > EndsAt)
        {
            throw new ArgumentOutOfRangeException(
                nameof(time),
                time,
                $"Executable bounded terminal time must be within {StartsAt.Milliseconds} through {EndsAt.Milliseconds} ms.");
        }

        return stateAt(time);
    }

    /// <summary>
    /// Preserves the selected analytic evaluator while inserting additional
    /// observable boundaries into its immutable phase schedule.
    /// </summary>
    internal ExecutableBoundedTerminalManeuverPlan WithAdditionalBoundaries(
        IEnumerable<SimulationTime> boundaries)
    {
        ArgumentNullException.ThrowIfNull(boundaries);
        SimulationTime[] ordered = boundaries
            .Distinct()
            .OrderBy(static boundary => boundary)
            .ToArray();
        if (ordered.Any(boundary => boundary <= StartsAt || boundary >= EndsAt))
        {
            throw new ArgumentOutOfRangeException(
                nameof(boundaries),
                "Additional maneuver boundaries must be strictly inside the complete plan.");
        }

        var split = new List<ManeuverScheduledPhase>(
            Phases.Count + ordered.Length);
        int boundaryIndex = 0;
        foreach (ManeuverScheduledPhase phase in Phases)
        {
            SimulationTime cursor = phase.StartsAt;
            while (boundaryIndex < ordered.Length
                && ordered[boundaryIndex] < phase.EndsAt)
            {
                SimulationTime boundary = ordered[boundaryIndex++];
                if (boundary > cursor)
                {
                    split.Add(new ManeuverScheduledPhase(
                        phase.Kind,
                        cursor,
                        boundary));
                    cursor = boundary;
                }
            }

            split.Add(new ManeuverScheduledPhase(
                phase.Kind,
                cursor,
                phase.EndsAt));
            if (boundaryIndex < ordered.Length
                && ordered[boundaryIndex] == phase.EndsAt)
            {
                boundaryIndex++;
            }
        }

        if (boundaryIndex != ordered.Length)
        {
            throw new InvalidOperationException(
                "An additional maneuver boundary did not intersect the phase schedule.");
        }

        return new ExecutableBoundedTerminalManeuverPlan(
            Kind,
            StartsAt,
            EndsAt,
            stateAt,
            payload,
            split,
            InteractionCurves,
            radialCoast,
            radialRoute);
    }

    private static InvalidOperationException InvalidPayload<TKind>(
        TKind kind) =>
        new($"The {kind} bounded terminal outcome has no executable payload.");

    /// <summary>
    /// Dispatches an inclusive boundary to the preceding corner segment, then
    /// delegates every later timestamp to the unchanged terminal evaluator.
    /// </summary>
    private static ShipKinematicState StateAtWaypointRoute(
        IReadOnlyList<AnalyticManeuverSegment> transitions,
        ExecutableBoundedTerminalManeuverPlan terminalPlan,
        SimulationTime time)
    {
        foreach (AnalyticManeuverSegment transition in transitions)
        {
            if (time <= transition.EndsAt)
            {
                return transition.StateAt(time);
            }
        }

        return terminalPlan.StateAt(time);
    }
}
