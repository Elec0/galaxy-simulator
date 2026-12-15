namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    internal sealed record PreparedLinkedRoute(ExecutableBoundedTerminalManeuverPlan Plan,
        IReadOnlyList<int> WaypointIndices, IReadOnlyList<ShipOrderId> Successors);

    /// <summary>Copies motion inputs and successor identities so a worker can solve without reading live orders.</summary>
    private sealed record LinkedRouteRequest(LocalRouteRequest Route, ShipOrderId[] Successors)
    {
        /// <summary>Solves the captured route. A null result means the captured extension cannot fly through its waypoints.</summary>
        internal PreparedLinkedRoute? Solve()
        {
            PreparedLocalRoute selected = Route.Solve();
            return selected.Plan is { } plan ? new PreparedLinkedRoute(plan, selected.WaypointIndices, Successors) : null;
        }
    }

    /// <summary>Proves an active extension before allocating an order or interrupting the current maneuver.</summary>
    private bool TryPrepareLinkedAppend(MoveOrderProposal proposal, out PreparedLinkedRoute? extension)
    {
        LinkedRouteRequest? request = CaptureLinkedAppend(proposal);
        extension = request?.Solve();
        return request is null || extension is not null;
    }

    /// <summary>Captures an eligible fly-through append from its committed predecessor, if it extends the active route.</summary>
    private LinkedRouteRequest? CaptureLinkedAppend(MoveOrderProposal proposal)
    {
        if (_orders.GetActive(proposal.ShipId) is not { Plan: { } plan } active
            || _movement.GetState(proposal.ShipId) is not ShipSpatialState.AnalyticManeuver moving
            || active.MotionId != moving.Maneuver.MotionId)
            return null;

        var appended = new ShipOrder(default, proposal.Source, proposal.Destination, proposal.RequestedHeading)
        {
            FlyThroughPrevious = true,
        };
        TravelLeg[] remaining = plan.Legs.Skip(active.NextLegIndex).ToArray();
        ShipOrder[] successors = FindLinkedSuccessors(proposal.ShipId, active, remaining, appended);
        if (successors.Length == 0 || successors[^1] != appended) return null;

        ShipKinematicState current = moving.Maneuver.Plan.StateAt(CurrentTime);
        PreciseManeuverRemainder remainder = moving.Maneuver.Plan.RadialSampleAt(CurrentTime)?.EvaluatePrecise(CurrentTime).Remainder ?? default;
        bool dropCruise = moving.Maneuver.CurrentPhase?.Kind is ManeuverPhaseKind.CruiseTravel or ManeuverPhaseKind.CruiseDropoutBrake;
        return CaptureLinkedRoute(CurrentTime, current, remainder, remaining, successors,
            ResolveManeuverCapability(proposal.ShipId), dropCruise);
    }

    /// <summary>Finds the FIFO prefix that can fly through compatible positions before a required stop.</summary>
    private ShipOrder[] FindLinkedSuccessors(ShipId ship, ShipOrder active, TravelLeg[] remaining, ShipOrder? appended = null)
    {
        if (active.Action is not null || active.RequestedHeading is not null
            || active.Destination is not NavigationDestination.Position activeDestination || remaining.Length == 0
            || remaining.Any(leg => leg is not TravelLeg.Local || leg.Duration == SimulationDuration.Zero)
            || remaining[^1] is not TravelLeg.Local last || last.Destination != activeDestination.Value) return [];

        IEnumerable<ShipOrder> queued = _orders.QueuedMoves(ship);
        if (appended is not null) queued = queued.Append(appended);
        var successors = new List<ShipOrder>();
        SystemPosition origin = activeDestination.Value;
        foreach (ShipOrder order in queued)
        {
            if (!order.FlyThroughPrevious || order.Action is not null || order.Source != active.Source
                || order.Destination is not NavigationDestination.Position position
                || position.Value.SystemId != origin.SystemId || position.Value == origin
                || Plan(ship, origin, order.Destination) is not NavigationPlanResult.Planned
                    { Plan.Legs: [TravelLeg.Local local] }
                || local.Origin != origin || local.Destination != position.Value || local.Duration == SimulationDuration.Zero)
                break;

            successors.Add(order);
            if (order.RequestedHeading is not null) break;
            origin = position.Value;
        }
        return successors.ToArray();
    }

    /// <summary>Plans a single physical trajectory while retaining each crossed order's identity.</summary>
    private static bool TryPrepareLinkedRoute(SimulationTime at, ShipKinematicState start, PreciseManeuverRemainder remainder,
        TravelLeg[] remaining, ShipOrder[] linked, EffectiveShipManeuverCapability capability, bool dropCruise,
        out PreparedLinkedRoute? route)
    {
        route = CaptureLinkedRoute(at, start, remainder, remaining, linked, capability, dropCruise).Solve();
        return route is not null;
    }

    /// <summary>Copies consecutive local destinations and their order IDs before physical planning begins.</summary>
    private static LinkedRouteRequest CaptureLinkedRoute(SimulationTime at, ShipKinematicState start,
        PreciseManeuverRemainder remainder, TravelLeg[] remaining, ShipOrder[] linked,
        EffectiveShipManeuverCapability capability, bool dropCruise)
    {
        var destinations = remaining.Cast<TravelLeg.Local>().Select(leg => leg.Destination)
            .Concat(linked.Select(order => ((NavigationDestination.Position)order.Destination).Value)).ToArray();
        var route = new LocalRouteRequest(at, start, remainder, destinations, linked[^1].RequestedHeading, capability, dropCruise);
        return new LinkedRouteRequest(route, linked.Select(order => order.Id).ToArray());
    }

    /// <summary>Transfers the physical binding to the next order at an intermediate destination.</summary>
    private void PromoteLinkedMove(ShipId ship, ShipOrder prior, TravelLeg.Local crossed, ScheduledTerminalManeuver motion,
        SimulationTime now, List<ShipOrderTransition> transitions)
    {
        IReadOnlyList<ShipOrderId> successors = prior.LinkedMoveOrders;
        _orders.CompleteActive(ship, prior.Id, transitions);
        if (_orders.GetActive(ship) is not { Destination: NavigationDestination.Position destination } next
            || next.Id != successors[0])
            throw new InvalidOperationException($"Ship {ship} lost the next selected fly-through order.");

        SimulationTime endsAt = successors.Count == 1 ? motion.Plan.EndsAt
            : motion.Plan.Phases[motion.WaypointPhaseIndices.First(index => index >= motion.CurrentPhaseIndex)].EndsAt;
        var duration = new SimulationDuration(endsAt.Milliseconds - now.Milliseconds);
        _orders.SetPlan(ship, next.Id, new TravelPlan(next.Destination,
            [new TravelLeg.Local(crossed.Destination, destination.Value, duration)]), transitions);
        _orders.BindMotion(ship, next.Id, motion.MotionId, successors.Skip(1).ToArray());
    }

    /// <summary>Checks that selected order links and pending physical waypoint boundaries describe the same route.</summary>
    private static CheckpointValidationFailure? ValidateLinkedMoveCheckpoints(GameSessionRuntimeCheckpoint checkpoint)
    {
        var spatial = checkpoint.Movement.Actors.ToDictionary(actor => actor.ShipId, actor => actor.State);
        for (int index = 0; index < checkpoint.Orders.Actors.Count; index++)
        {
            if (checkpoint.Orders.Actors[index] is not { } actor) continue;
            ShipOrderWorkSetCheckpoint? work = actor.Override ?? actor.Base;
            if (work?.Active is not { } active) continue;
            var motion = spatial.GetValueOrDefault(actor.ShipId) as ShipSpatialStateCheckpoint.AnalyticManeuver;
            int ownLegs = (active.Plan?.Legs.Count ?? 0) - active.NextLegIndex;
            int[] pending = motion?.WaypointPhaseIndices.Where(phase => phase >= motion.CurrentPhaseIndex).ToArray() ?? [];
            if (active.LinkedMoveOrders is null && (pending.Length == 0 || pending.Length < ownLegs)) continue;

            var failure = new CheckpointValidationFailure($"$.checkpoint.orders.actors[{index}].linkedMoveOrders",
                "A linked order prefix must match its selected physical waypoints and terminal position.");
            if (motion is null || active.MotionId != motion.Id || active.LinkedMoveOrders is not { Count: > 0 } links
                || active.Plan is not { } activePlan || ownLegs < 1 || pending.Length != ownLegs + links.Count - 1)
                return failure;

            var destinations = new List<SystemPosition>(pending.Length + 1);
            foreach (TravelLeg leg in activePlan.Legs.Skip(active.NextLegIndex))
            {
                if (leg is not TravelLeg.Local local) return failure;
                destinations.Add(local.Destination);
            }
            ShipHeading? requestedHeading = null;
            for (int linkIndex = 0; linkIndex < links.Count; linkIndex++)
            {
                if (linkIndex >= work.Queue.Count || work.Queue[linkIndex] is not
                    { Destination: NavigationDestination.Position position } successor
                    || successor.Id != links[linkIndex] || requestedHeading is not null
                    || destinations[^1].SystemId != position.Value.SystemId || destinations[^1] == position.Value)
                    return failure;
                destinations.Add(position.Value);
                requestedHeading = successor.RequestedHeading;
            }
            for (int waypoint = 0; waypoint < pending.Length; waypoint++)
            {
                ShipKinematicState state = motion.Plan.StateAt(motion.Plan.Phases[pending[waypoint]].EndsAt);
                if (state.Velocity == ShipVelocity.Zero || !ManeuverArrival.IsFlyThroughWaypointReached(state, destinations[waypoint]))
                    return failure;
            }
            if (!ManeuverArrival.EvaluateTerminal(motion.Plan.StateAt(motion.Plan.EndsAt), destinations[^1], requestedHeading).IsSatisfied)
                return failure;
        }
        return null;
    }
}
