namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    /// <summary>Starts the next admitted order using the exact fractions retained from the previous controller or route.</summary>
    private void StartOrContinueOrders(
        ShipId shipId,
        ICollection<ShipOrderTransition> transitions,
        List<GameFactProposal> factProposals,
        PreciseManeuverRemainder remainder = default,
        bool dropCruise = false,
        PreparedLocalRoute? preparedRoute = null)
    {
        ArgumentNullException.ThrowIfNull(transitions);
        ArgumentNullException.ThrowIfNull(factProposals);
        while (_orders.GetActive(shipId) is { } active)
        {
            if (PrepareCargoApproach(shipId, active, transitions)) return;
            if (PrepareSensorApproach(shipId, active, transitions)) return;
            NavigationDestination destination = CargoDestination(shipId, active);
            SystemPosition? availablePosition = _movement.PositionAt(
                shipId,
                CurrentTime);
            if (availablePosition is null)
            {
                if (_movement.GetState(shipId)
                    is not ShipSpatialState.ConnectorTransit)
                {
                    throw new InvalidOperationException(
                        $"Order actor {shipId} has no spatial state.");
                }

                _orders.WaitForTransitCompletion(
                    shipId,
                    active.Id,
                    transitions);
                return;
            }

            SystemPosition current = availablePosition.Value;
            if (active.Plan is null)
            {
                NavigationPlanResult result = Plan(
                    shipId,
                    current,
                    destination);
                if (result is NavigationPlanResult.Unreachable)
                {
                    _orders.FailActive(
                        shipId,
                        active.Id,
                        transitions);
                    continue;
                }

                TravelPlan plan = ((NavigationPlanResult.Planned)result).Plan;
                ValidateExecutablePlan(current, destination, plan);
                _orders.SetPlan(
                    shipId,
                    active.Id,
                    plan,
                    transitions);
            }

            TravelLeg? nextLeg = _orders.NextLeg(shipId, active.Id);
            if (nextLeg is null)
            {
                if (RuntimeDestinationSatisfied(
                        shipId,
                        current,
                        destination,
                        active.RequestedHeading))
                {
                    _orders.CompleteActive(
                        shipId,
                        active.Id,
                        transitions);
                    continue;
                }

                // Navigation can produce no leg at the goal position even
                // when the ship still needs to stop or turn there.
                if (DestinationSatisfied(current, destination))
                {
                    ShipKinematicState start = _movement.KinematicStateAt(
                        shipId,
                        CurrentTime)
                        ?? throw new InvalidOperationException(
                            $"Ship {shipId} has no system-local kinematic state.");
                    EffectiveShipManeuverCapability capability =
                        ResolveManeuverCapability(shipId);
                    PreparedLocalRoute selected = preparedRoute ?? SelectLocalRoute(CurrentTime, start, remainder, [current],
                        active.RequestedHeading, capability, dropCruise);
                    if (selected.Plan is not { } terminalPlan)
                    {
                        _orders.FailActive(shipId, active.Id, transitions);
                        continue;
                    }

                    StartTerminalManeuver(
                        shipId,
                        active,
                        terminalPlan!,
                        waypointPhaseIndices: [],
                        factProposals);
                    return;
                }

                throw new InvalidOperationException(
                    $"Order {active.Id} exhausted its plan before reaching its destination.");
            }

            switch (nextLeg)
            {
                case TravelLeg.Local local:
                    {
                        if (local.Duration == SimulationDuration.Zero
                            || local.Origin == local.Destination)
                        {
                            _orders.CompleteLeg(shipId, active.Id, null);
                            continue;
                        }

                        ShipKinematicState start = _movement.KinematicStateAt(
                            shipId,
                            CurrentTime)
                            ?? throw new InvalidOperationException(
                                $"Ship {shipId} has no system-local kinematic state.");
                        EffectiveShipManeuverCapability capability =
                            ResolveManeuverCapability(shipId);
                        TravelPlan route = active.Plan
                            ?? throw new InvalidOperationException(
                                $"Order {active.Id} has no travel plan.");
                        TravelLeg[] remaining = route.Legs
                            .Skip(active.NextLegIndex)
                            .ToArray();
                        ShipOrder[] linked = FindLinkedSuccessors(shipId, active, remaining);
                        if (linked.Length > 0)
                        {
                            if (TryPrepareLinkedRoute(CurrentTime, start, remainder, remaining, linked, capability,
                                dropCruise, out PreparedLinkedRoute? joined))
                            {
                                StartTerminalManeuver(shipId, active, joined!.Plan, joined.WaypointIndices, factProposals, joined.Successors);
                                return;
                            }
                            _orders.FailActive(shipId, active.Id, transitions);
                            continue;
                        }
                        PreparedLocalRoute selected = preparedRoute ?? SelectLocalLegRoute(CurrentTime, start, remainder,
                            remaining, local, active.RequestedHeading, capability, dropCruise);
                        if (selected.Plan is not { } plan)
                        {
                            _orders.FailActive(shipId, active.Id, transitions);
                            continue;
                        }

                        StartTerminalManeuver(
                            shipId,
                            active,
                            plan,
                            selected.WaypointIndices,
                            factProposals);
                        return;
                    }
                case TravelLeg.Connector connector:
                    {
                        ConnectorTransitCommit<GameEvent> commit =
                            _movement.CommitStartConnector(
                                shipId,
                                connector,
                                CurrentTime,
                                movement =>
                                    (GameEvent)new GameEvent.SpatialMovement(movement));
                        ConnectorTransitSegment transit = commit.Transit;
                        AgendaCommitResult agendaCommit = AgendaCommitOwner.Commit(
                            _agenda,
                            [commit.EventProposal]);
                        _movement.BindCompletionEvent(
                            shipId,
                            AssertSingleEventKey(agendaCommit));
                        _orders.BindTransit(shipId, active.Id, transit.Id);
                        factProposals.Add(PhysicalWorkStartedProposal(
                            shipId,
                            transit.Id.Value,
                            new ShipConnectorTransitStartedFact(
                                shipId,
                                Snapshot(transit),
                                active.Id)));
                        return;
                    }
                default:
                    throw new InvalidOperationException(
                        $"Unsupported travel leg {nextLeg.GetType().Name}.");
            }
        }
    }

    internal sealed record PreparedLocalRoute(ExecutableBoundedTerminalManeuverPlan? Plan, IReadOnlyList<int> WaypointIndices);

    /// <summary>Contains only copied route inputs. Evaluation requires no reads from the simulation owner.</summary>
    private readonly record struct LocalRouteRequest(SimulationTime At, ShipKinematicState Start, PreciseManeuverRemainder Remainder,
        SystemPosition[] Destinations, ShipHeading? EndingHeading, EffectiveShipManeuverCapability Capability, bool DropCruise)
    {
        internal PreparedLocalRoute Solve() => SelectLocalRoute(At, Start, Remainder, Destinations, EndingHeading, Capability, DropCruise);
    }

    private static PreparedLocalRoute SelectLocalLegRoute(SimulationTime at, ShipKinematicState start,
        PreciseManeuverRemainder remainder, IReadOnlyList<TravelLeg> remaining, TravelLeg.Local first,
        ShipHeading? requestedHeading, EffectiveShipManeuverCapability capability, bool dropCruise) =>
        CaptureLocalLegRoute(at, start, remainder, remaining, first, requestedHeading, capability, dropCruise).Solve();

    /// <summary>Captures consecutive local legs, stopping at a connector boundary.</summary>
    private static LocalRouteRequest CaptureLocalLegRoute(SimulationTime at, ShipKinematicState start,
        PreciseManeuverRemainder remainder, IReadOnlyList<TravelLeg> remaining, TravelLeg.Local first,
        ShipHeading? requestedHeading, EffectiveShipManeuverCapability capability, bool dropCruise)
    {
        bool allLocal = remaining.All(static leg => leg is TravelLeg.Local);
        SystemPosition[] destinations = allLocal
            ? remaining.Cast<TravelLeg.Local>().Select(static leg => leg.Destination).ToArray()
            : [first.Destination];
        return new LocalRouteRequest(at, start, remainder, destinations, allLocal ? requestedHeading : null, capability, dropCruise);
    }

    private static PreparedLocalRoute SelectLocalRoute(SimulationTime at, ShipKinematicState start,
        PreciseManeuverRemainder remainder, SystemPosition[] destinations, ShipHeading? endingHeading,
        EffectiveShipManeuverCapability capability, bool dropCruise)
    {
        TrySelectRadialRoute(at, start, remainder, destinations, endingHeading, capability, dropCruise,
            out ExecutableBoundedTerminalManeuverPlan? plan, out IReadOnlyList<int> waypointIndices);
        return new PreparedLocalRoute(plan, waypointIndices);
    }

    /// <summary>Selects one continuous local route from captured motion state and time, without reading or changing session owners.</summary>
    private static bool TrySelectRadialRoute(SimulationTime at, ShipKinematicState start, PreciseManeuverRemainder remainder,
        SystemPosition[] destinations, ShipHeading? terminalHeading, EffectiveShipManeuverCapability capability, bool dropCruise,
        out ExecutableBoundedTerminalManeuverPlan? plan, out IReadOnlyList<int> waypointPhaseIndices)
    {
        plan = null;
        waypointPhaseIndices = [];
        ShipKinematicState originalStart = start;
        RadialRoutePhase? dropout = null;
        if (dropCruise && !TryPlanCruiseDropout(ref at, ref start, ref remainder, destinations[0], capability, out dropout)) return false;

        SystemPosition terminal = destinations[^1];
        SystemPosition[] waypoints = destinations.Length == 1 ? [] : destinations[..^1];
        if ((waypoints.Length == 0 || WaypointManeuverPlan.HasOrderedCollinearWaypoints(originalStart.Position, terminal, waypoints))
            && RadialRoutePlanner.TryPlan(at, start, remainder, terminal, terminalHeading, capability, out RadialRoutePlan? direct))
        {
            ExecutableBoundedTerminalManeuverPlan executable = BuildRadialRoute(direct, dropout, terminal, terminalHeading);
            if (waypoints.Length == 0)
            {
                plan = executable;
                return true;
            }

            if (WaypointManeuverPlan.TryCreate(executable, originalStart, terminal, waypoints, out WaypointManeuverPlan? through))
            {
                plan = through!.Plan;
                waypointPhaseIndices = through.WaypointPhaseIndices;
                return true;
            }
        }

        if (destinations.Length == 1 || !RadialWaypointPlanner.TryPlan(at, start, remainder, destinations,
                terminalHeading, capability, out RadialRoutePlan? route, out IReadOnlyList<SimulationTime> waypointTimes)) return false;

        plan = BuildRadialRoute(route!, dropout, terminal, terminalHeading);
        var indices = new List<int>(waypointTimes.Count);
        for (int index = 0; index < plan.Phases.Count && indices.Count < waypointTimes.Count; index++)
            if (plan.Phases[index].EndsAt == waypointTimes[indices.Count]) indices.Add(index);
        if (indices.Count != waypointTimes.Count)
            throw new InvalidOperationException("A selected radial route lost an admitted waypoint boundary.");
        waypointPhaseIndices = indices.AsReadOnly();
        return true;
    }

    private static ExecutableBoundedTerminalManeuverPlan BuildRadialRoute(RadialRoutePlan route, RadialRoutePhase? dropout,
        SystemPosition destination, ShipHeading? heading) => ExecutableBoundedTerminalManeuverPlan.FromRadialRoute(
            dropout is null ? route : new RadialRoutePlan([dropout, .. route.Phases]), destination, heading);

    /// <summary>Turns the nose toward the next leg while ordinary drag slows the interrupted drift course.</summary>
    private static bool TryPlanCruiseDropout(ref SimulationTime at, ref ShipKinematicState state,
        ref PreciseManeuverRemainder remainder, SystemPosition destination,
        EffectiveShipManeuverCapability capability, out RadialRoutePhase? dropout)
    {
        const int maximumSamples = 8_000;
        RadialFlightCapability radial = RadialFlightCapability.From(capability);
        ulong entrySpeed = RadialCruisePolicy.EntrySpeed(radial.OrdinaryEquilibrium);
        long dx = destination.Position.X.Units - state.Position.Position.X.Units;
        long dy = destination.Position.Y.Units - state.Position.Position.Y.Units;
        ShipHeading requested = dx == 0 && dy == 0 ? state.Heading : ManeuverHeadingProjection.ResolveCourseHeading(dx, dy);
        SimulationDuration duration = ManualFlightMotion.SampleDuration;
        var samples = new List<AnalyticManeuverSegment>();
        dropout = null;
        while (ManeuverVector.SpeedMagnitude(state.Velocity) > entrySpeed)
        {
            if (samples.Count == maximumSamples) return false;

            long toHeading = state.Heading.ShortestTurnTo(requested);
            long requestedRate = toHeading * 1_000 / (long)duration.Milliseconds;
            long limit = checked((long)capability.TurnRate.MillidegreesPerSecond);
            var ordinaryTurn = new ShipAngularRate(Math.Clamp(requestedRate, -limit, limit));
            ShipAngularRate steering = RadialCruisePolicy.SteeringRate(ordinaryTurn, state.Velocity, radial.OrdinaryEquilibrium);
            // Course replacement turns the hull while drag continues to oppose the inherited velocity.
            AnalyticManeuverSegment sample = ThrustAndDragMotion.PlanThrustInterval(at, duration,
                state, remainder, radial.Drag, ShipAcceleration.Zero, steering);
            if (ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(sample) is not null) return false;

            samples.Add(sample);
            at = sample.EndsAt;
            (state, remainder) = sample.EvaluatePrecise(at);
        }

        if (samples.Count > 0) dropout = new RadialRoutePhase(ManeuverPhaseKind.CruiseDropoutBrake, samples.AsReadOnly());
        return true;
    }

    /// <summary>
    /// Commits and binds one already-selected analytic schedule, retaining the
    /// active order link and any route waypoint phase identities atomically.
    /// </summary>
    private void StartTerminalManeuver(
        ShipId shipId,
        ShipOrder active,
        ExecutableBoundedTerminalManeuverPlan plan,
        IReadOnlyList<int> waypointPhaseIndices,
        List<GameFactProposal> factProposals,
        IReadOnlyList<ShipOrderId>? linkedMoveOrders = null)
    {
        TerminalManeuverCommit<GameEvent> commit =
            _movement.CommitStartTerminalManeuver(
                shipId,
                plan,
                ManeuverObjective.FastestArrival,
                CurrentTime,
                movement =>
                    (GameEvent)new GameEvent.SpatialMovement(movement),
                waypointPhaseIndices);
        AgendaCommitResult agendaCommit = AgendaCommitOwner.Commit(
            _agenda,
            commit.EventProposals);
        _movement.BindTerminalManeuverEvents(
            shipId,
            agendaCommit.EventKeys);
        _orders.BindMotion(
            shipId,
            active.Id,
            commit.Maneuver.MotionId,
            linkedMoveOrders ?? []);
        factProposals.Add(PhysicalWorkStartedProposal(
            shipId,
            commit.Maneuver.MotionId.Value,
            new ShipLocalMotionStartedFact(
                shipId,
                Snapshot(commit.Maneuver),
                active.Id)));

        // A moving start already within the entry gate can enter cruise
        // before this route has had any scheduled phase boundary.
        if (plan.Kind == BoundedTerminalPlanKind.RadialRoute && plan.Phases[0].Kind == ManeuverPhaseKind.CruiseTravel)
        {
            ShipKinematicState state = plan.StateAt(CurrentTime);
            factProposals.Add(PhysicalCruiseTransitionProposal(shipId, commit.Maneuver.MotionId.Value, 0,
                new ShipCruiseEnteredFact(shipId, commit.Maneuver.MotionId, state.Position, state.Velocity, CurrentTime, active.Id)));
        }
    }

    /// <summary>
    /// Schedules orderless passive deceleration from the ship's exact
    /// materialized cancellation state. A ship already at rest needs no work.
    /// </summary>
    private void StartPassiveDrag(ShipId shipId, PreciseManeuverRemainder remainder = default)
    {
        ShipKinematicState? localState = _movement.KinematicStateAt(
            shipId,
            CurrentTime);
        // Connector traversal remains authoritative after its order is
        // cancelled and has no system-local velocity to decelerate.
        if (localState is null
            && _movement.GetState(shipId) is ShipSpatialState.ConnectorTransit)
        {
            return;
        }

        ShipKinematicState start = localState
            ?? throw new InvalidOperationException(
                $"Ship {shipId} has no system-local kinematic state.");
        if (start.Velocity == ShipVelocity.Zero)
        {
            return;
        }

        RadialDragProfile drag = RadialFlightCapability.From(ResolveManeuverCapability(shipId)).Drag;
        CommitRadialCoast(shipId, new ExecutableManeuverPayload.RadialCoast(
            CurrentTime, start, remainder,
            drag.StockForwardThrust, drag.LowSpeedDrag.MillimetersPerSecondSquared, drag.StockOrdinarySpeed));
    }

    /// <summary>Commits one passive coast window without binding an order or publishing motion facts.</summary>
    private void CommitRadialCoast(ShipId shipId, ExecutableManeuverPayload.RadialCoast selected)
    {
        TerminalManeuverCommit<GameEvent> commit =
            _movement.CommitStartTerminalManeuver(
                shipId,
                ExecutableBoundedTerminalManeuverPlan.FromRadialCoast(selected),
                ManeuverObjective.ShortestPath,
                CurrentTime,
                movement =>
                    (GameEvent)new GameEvent.SpatialMovement(movement));
        AgendaCommitResult agendaCommit = AgendaCommitOwner.Commit(
            _agenda,
            commit.EventProposals);
        _movement.BindTerminalManeuverEvents(
            shipId,
            agendaCommit.EventKeys);
    }

    /// <summary>
    /// Resolves the current base design at its authored mass. Typed equipment
    /// contributions remain owned by TASK-068 and can replace this lookup
    /// without changing maneuver planning or schedule ownership.
    /// </summary>
    private EffectiveShipManeuverCapability ResolveManeuverCapability(
        ShipId shipId)
    {
        GameSessionShip ship = _lifecycle.GetRequiredShip(shipId);
        ShipManeuverCapability capability = _maneuverCapabilities.GetValueOrDefault(
            ship.DesignId)
            ?? throw new InvalidOperationException(
                $"Ship {shipId} has no maneuver capability for design {ship.DesignId}.");
        return capability.ResolveForMass(capability.BaseMassKilograms);
    }

    /// <summary>Materializes motion at the commit timestamp and returns any exact fractions needed by replacement movement.</summary>
    private PreciseManeuverRemainder EndActiveLocalMotion(
        ShipId shipId,
        LocalMotionEndReason reason,
        List<GameFactProposal> factProposals)
    {
        ArgumentNullException.ThrowIfNull(factProposals);
        ShipSpatialState? state = _movement.GetState(shipId);
        if (state is not ShipSpatialState.Moving
            && state is not ShipSpatialState.AnalyticManeuver)
        {
            return default;
        }

        PreciseManeuverRemainder remainder = state is ShipSpatialState.AnalyticManeuver sampled
            ? sampled.Maneuver.Plan.RadialSampleAt(CurrentTime)?.EvaluatePrecise(CurrentTime).Remainder ?? default
            : default;
        if (state is ShipSpatialState.AnalyticManeuver
            {
                Maneuver.Plan.Kind: BoundedTerminalPlanKind.PassiveDrag,
            })
        {
            AgendaCancellationCheck passiveCancellation =
                _movement.TryInterruptTerminalManeuver(
                    shipId,
                    CurrentTime,
                    _agenda,
                    movement =>
                        (GameEvent)new GameEvent.SpatialMovement(movement),
                    out _);
            if (passiveCancellation != AgendaCancellationCheck.Matches)
            {
                throw new InvalidOperationException(
                    $"Ship {shipId} passive drag cancellation did not match its pending agenda event.");
            }

            return remainder;
        }

        ShipOrder active = _orders.GetActive(shipId)
            ?? throw new InvalidOperationException(
                $"Ship {shipId} has local motion without an active order.");
        LocalMotionSnapshot motion;
        switch (state)
        {
            case ShipSpatialState.Moving moving:
                motion = Snapshot(moving.Motion);
                if (!_movement.CommitCancel(shipId, CurrentTime))
                {
                    throw new InvalidOperationException(
                        $"Ship {shipId} local motion disappeared before cancellation commit.");
                }

                break;
            case ShipSpatialState.AnalyticManeuver analytic:
                motion = Snapshot(analytic.Maneuver);
                bool wasCruising = analytic.Maneuver.CurrentPhase?.Kind
                    == ManeuverPhaseKind.CruiseTravel;
                AgendaCancellationCheck cancellation =
                    _movement.TryInterruptTerminalManeuver(
                        shipId,
                        CurrentTime,
                        _agenda,
                        movement =>
                            (GameEvent)new GameEvent.SpatialMovement(movement),
                        out ManeuverInterruption? interruption);
                if (cancellation != AgendaCancellationCheck.Matches
                    || interruption is null)
                {
                    throw new InvalidOperationException(
                        $"Ship {shipId} maneuver cancellation did not match its pending agenda events.");
                }

                if (wasCruising
                    && reason == LocalMotionEndReason.ReplacedByCommand)
                {
                    ShipKinematicState dropout = interruption.MaterializedState;
                    factProposals.Add(PhysicalCruiseTransitionProposal(
                        shipId,
                        analytic.Maneuver.MotionId.Value,
                        analytic.Maneuver.CurrentPhaseIndex,
                        new ShipCruiseDroppedOutFact(
                            shipId,
                            analytic.Maneuver.MotionId,
                            dropout.Position,
                            dropout.Velocity,
                            CurrentTime,
                            active.Id)));
                }

                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported local movement state {state.GetType().Name}.");
        }

        SystemPosition finalPosition = _movement.PositionAt(shipId, CurrentTime)
            ?? throw new InvalidOperationException(
                $"Ship {shipId} has no materialized position after cancelling local motion.");
        factProposals.Add(PhysicalWorkEndedProposal(
            shipId,
            motion.Id.Value,
            new ShipLocalMotionEndedFact(
                shipId,
                motion,
                finalPosition,
                CurrentTime,
                reason,
                active.Id)));
        return remainder;
    }

    /// <summary>
    /// Prepares exact cancellation records for the removed actor's active
    /// movement and verifies their identity against the agenda without
    /// changing either owner.
    /// </summary>
    private EntityRemovalResult.Rejected? PrepareMovementCancellations(
        PreparedEntityRemoval removal,
        out PreparedMovementCancellation[] cancellations)
    {
        if (_movement.GetState(removal.ShipId)
            is ShipSpatialState.AnalyticManeuver analytic)
        {
            IReadOnlyList<PendingManeuverScheduleEvent> pending =
                analytic.Maneuver.PendingEvents
                ?? throw new InvalidOperationException(
                    $"Ship {removal.ShipId} has an unbound analytic maneuver.");
            var prepared = new PreparedMovementCancellation[pending.Count];
            for (int index = 0; index < pending.Count; index++)
            {
                PendingManeuverScheduleEvent boundary = pending[index];
                GameEvent expected = new GameEvent.SpatialMovement(
                    new SpatialMovementEvent.Maneuver(
                        removal.ShipId,
                        boundary.Payload));
                AgendaCancellationCheck boundaryCheck = _agenda.CheckCancellation(
                    boundary.EventKey,
                    boundary.Generation,
                    expected);
                if (boundaryCheck != AgendaCancellationCheck.Matches)
                {
                    cancellations = [];
                    EntityRemovalRejectionReason reason =
                        boundaryCheck == AgendaCancellationCheck.Missing
                            ? EntityRemovalRejectionReason.PendingMovementEventMissing
                            : EntityRemovalRejectionReason.PendingMovementEventMismatch;
                    return new EntityRemovalResult.Rejected(
                        removal.Request,
                        reason);
                }

                prepared[index] = new PreparedMovementCancellation(
                    boundary.EventKey,
                    boundary.Generation,
                    expected);
            }

            Array.Sort(prepared, static (left, right) =>
                left.EventKey.CompareTo(right.EventKey));
            cancellations = prepared;
            return null;
        }

        PendingMovementCompletion? completion =
            _movement.GetPendingCompletion(removal.ShipId);
        if (completion is null)
        {
            cancellations = [];
            return null;
        }

        GameEvent expectedEvent = completion switch
        {
            PendingMovementCompletion.Arrival arrival =>
                new GameEvent.SpatialMovement(new SpatialMovementEvent.Arrive(
                    arrival.ShipId,
                    arrival.MotionId,
                    arrival.Generation)),
            PendingMovementCompletion.Emergence emergence =>
                new GameEvent.SpatialMovement(new SpatialMovementEvent.Emerge(
                    emergence.ShipId,
                    emergence.TransitId,
                    emergence.Generation)),
            _ => throw new InvalidOperationException(
                $"Unsupported pending movement completion {completion.GetType().Name}."),
        };
        AgendaCancellationCheck check = _agenda.CheckCancellation(
            completion.EventKey,
            completion.Generation,
            expectedEvent);
        if (check != AgendaCancellationCheck.Matches)
        {
            cancellations = [];
            EntityRemovalRejectionReason reason = check == AgendaCancellationCheck.Missing
                ? EntityRemovalRejectionReason.PendingMovementEventMissing
                : EntityRemovalRejectionReason.PendingMovementEventMismatch;
            return new EntityRemovalResult.Rejected(removal.Request, reason);
        }

        cancellations =
        [
            new PreparedMovementCancellation(
                completion.EventKey,
                completion.Generation,
                expectedEvent),
        ];
        Array.Sort(cancellations, static (left, right) =>
            left.EventKey.CompareTo(right.EventKey));
        return null;
    }

    /// <summary>
    /// Extracts the one key created for a single movement completion proposal.
    /// </summary>

}
