using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    private readonly SortedDictionary<ShipId, AutonomousCargoShipCheckpoint> _autonomousCargo = new(EntityIdComparer<ShipId>.Instance);
    private GameplayCommandProcessor? _autonomousCargoCommands;
    private EventKey? _autonomousCargoWake;
    private bool _hasAutonomousCargoDesigns;
    private bool _autonomousCargoInputsDirty = true;
    private bool _autonomousCargoNeedsBoundary;

    private sealed record CargoWorkRead(GameSessionShip Ship, ActorControlSnapshot Control, CargoObjectView[] Scope,
        Quantity Capacity, int Offset, ulong Revision);
    private sealed record CargoWorkProposal(GameSessionShip Ship, ActorControlSnapshot Control,
        AutonomousCargoShipCheckpoint State, IReadOnlyList<(CargoObjectView Cargo, MoveOrderProposal Move)> Choices);

    /// <summary>Links the session's single command ledger and subscribes only when cargo selection is authored.</summary>
    internal void BindAutonomousCargoCommands(GameplayCommandProcessor commands)
    {
        _autonomousCargoCommands = commands;
        _hasAutonomousCargoDesigns = _cargoPolicy is not null && _shipDefinitions.Any(design => design.AutonomousCargoCollection);
        if (_hasAutonomousCargoDesigns) _facts.AfterCommit = ObserveAutonomousCargoFacts;
    }

    internal AutonomousCargoSelectionCheckpoint? CaptureAutonomousCargoSelection() =>
        _autonomousCargo.Count == 0 && _autonomousCargoWake is null ? null
            : new(Array.AsReadOnly(_autonomousCargo.Values.ToArray()), _autonomousCargoWake);

    internal void RestoreAutonomousCargoSelection(AutonomousCargoSelectionCheckpoint? checkpoint)
    {
        if (checkpoint is null) return;
        foreach (AutonomousCargoShipCheckpoint? ship in checkpoint.Ships) _autonomousCargo.Add(ship!.Ship, ship);
        _autonomousCargoWake = checkpoint.Wake;
    }

    private AutonomousCargoWorkView? CaptureAutonomousCargoWork(ShipId ship) =>
        _autonomousCargo.GetValueOrDefault(ship) is { } state
            ? new(state.Reason, state.Commitment, state.Reason == AutonomousCargoWaitReason.BindingDirection
                ? FindBlockingCargoDirection(ship)?.Direction.Faction : null) : null;

    /// <summary>Uses the existing exact swept observation service to wake idle selectors only at live cargo coverage boundaries.</summary>
    private SimulationTime? FindAutonomousCargoCoverageBoundary(SimulationTime through)
    {
        if (_cargo is null || _autonomousCargo.Count == 0) return null;
        HashSet<PrincipalId> waitingPrincipals = _autonomousCargo.Values
            .Where(state => state.Reason is AutonomousCargoWaitReason.NoVisibleCargo or AutonomousCargoWaitReason.NoViableCargo
                or AutonomousCargoWaitReason.Searching)
            .Select(state => _lifecycle.GetRequiredShip(state.Ship).PrincipalId).ToHashSet();
        if (waitingPrincipals.Count == 0) return null;
        InteractionSpatialReadView spatial = _movement.CaptureInteractionReadView(CurrentTime);
        ShipSensorCoverageInput[] sources = spatial.Participants.Select(participant => _lifecycle.GetRequiredShip(participant.Spatial.ShipId))
            .Where(ship => waitingPrincipals.Contains(ship.PrincipalId))
            .Select(ship => new ShipSensorCoverageInput(_lifecycle.Entities.GetEntityId(ship.Id)!.Value,
                ship.Id, ship.PrincipalId, _sensorRadii[ship.DesignId])).ToArray();
        // Forecast to the end of known motion phases independently of the caller's time step. Only
        // schedule a boundary when this advance reaches it so intervening inputs can revise the forecast.
        SimulationTime? due = DeployableObservationCrossings.Next(spatial, sources,
            _cargo.CaptureObjectViews().Select(cargo => cargo.Position), new(ulong.MaxValue), _interactionSession?.InteractionExecution);
        return due <= through ? due : null;
    }

    /// <summary>Relevant committed owner effects invalidate the discovery view before the next general wave.</summary>
    private void ObserveAutonomousCargoFacts(IReadOnlyList<GameFactEnvelope> facts)
    {
        foreach (GameFactEnvelope envelope in facts)
            if (envelope.Fact is EntityRemovedFact removed) _autonomousCargo.Remove(removed.ShipId);
        if (facts.Any(envelope => envelope.Fact is CargoObjectAppearedFact or CargoObjectDisappearedFact
            or CargoCollectedFact or EntityMaterializedFact or EntityRemovedFact or SensorDeployedFact or SensorPickedUpFact
            or SensorRemovedFact or StationCreatedFact or StationProjectCompletedFact or StationModuleChangedFact
            or StationModuleRemovedFact or StationRemovedFact
            or ShipLocalMotionEndedFact or ShipConnectorTransitCompletedFact
            or ShipOrderTransitionFact { NextStatus: ShipOrderStatus.Completed or ShipOrderStatus.Cancelled or ShipOrderStatus.Failed }))
            NotifyAutonomousCargoChanged();
    }

    /// <summary>Coalesces a committed input change at the first future decision that can observe it.</summary>
    private void NotifyAutonomousCargoChanged()
    {
        if (!_hasAutonomousCargoDesigns) return;
        _autonomousCargoInputsDirty = true;
        if (_agenda.CurrentPhase is null) ScheduleAutonomousCargoWake(CurrentTime);
        else if (_agenda.CurrentPhase == EventPhase.Decision && CurrentTime.Milliseconds < ulong.MaxValue)
        {
            _autonomousCargoNeedsBoundary = true;
            ScheduleAutonomousCargoWake(CurrentTime.Add(new(1)));
        }
    }

    /// <summary>Reads post-freight eligibility and evaluates a bounded page for each affected ship before committing any new order.</summary>
    private void ReconcileAutonomousCargo(SimulationTime now, bool freshFreight = false)
    {
        if (!_hasAutonomousCargoDesigns || _cargo is null) return;
        bool dirty = _autonomousCargoInputsDirty;
        if (!dirty && !freshFreight && _autonomousCargoWake?.Timestamp != now
            && _economicWake?.Timestamp != now && _factionPlanningWake?.Timestamp != now) return;
        _autonomousCargoInputsDirty = false;
        _autonomousCargoNeedsBoundary = false;
        var scopes = new Dictionary<PrincipalId, CargoObjectView[]>();
        var reads = new List<CargoWorkRead>();
        foreach (GameSessionShip ship in _lifecycle.Ships)
        {
            if (_lifecycle.GetOperationalShipDefinition(ship.DesignId)?.AutonomousCargoCollection != true) continue;
            AutonomousCargoShipCheckpoint? previous = _autonomousCargo.GetValueOrDefault(ship.Id);
            ActorControlSnapshot control = _control.Capture(ship.Id);
            if (CargoAvailability(ship.Id, control, previous) is { } blocked)
            {
                _autonomousCargo[ship.Id] = blocked;
                continue;
            }

            Quantity capacity = _lifecycle.GetRequiredCargo(ship.Id).RemainingCapacity;
            if (capacity == Quantity.Zero)
            {
                _autonomousCargo[ship.Id] = CargoWorkState(ship.Id, AutonomousCargoWaitReason.NoCapacity);
                continue;
            }
            if (!dirty && (previous is { Reason: AutonomousCargoWaitReason.NoVisibleCargo or AutonomousCargoWaitReason.NoViableCargo }
                || previous?.ContinueAt > now)) continue;

            if (!scopes.TryGetValue(ship.PrincipalId, out CargoObjectView[]? scope))
                scopes.Add(ship.PrincipalId, scope = CaptureCoveredCargo(ship.PrincipalId)
                    .OrderByDescending(cargo => cargo.OccupiedStorage.Units).ThenBy(cargo => cargo.EntityId.Value).ToArray());
            SystemPosition origin = ((ShipSpatialState.AtPosition)_movement.GetState(ship.Id)!).Position;
            ulong revision = CargoSourceRevision(scope, control.Revision, ship.ManeuverCapabilityRevision, origin, capacity);
            if (previous?.SourceRevision == revision
                && (previous.ContinueAt > now || previous.Reason is AutonomousCargoWaitReason.NoVisibleCargo or AutonomousCargoWaitReason.NoViableCargo))
                continue;

            if (scope.Length == 0)
            {
                _autonomousCargo[ship.Id] = CargoWorkState(ship.Id, AutonomousCargoWaitReason.NoVisibleCargo, revision);
                continue;
            }
            if (previous?.SourceRevision == revision && previous.Commitment is { } prior
                && _orders.CaptureCurrent(ship.Id) is { Status: ShipOrderStatus.Failed, Id: var failed } && failed == prior)
            {
                _autonomousCargo[ship.Id] = CargoWorkState(ship.Id, AutonomousCargoWaitReason.NoViableCargo, revision);
                continue;
            }
            int offset = previous?.SourceRevision == revision && previous.Offset < scope.Length ? previous.Offset : 0;
            reads.Add(new(ship, control, scope, capacity, offset, revision));
        }

        // Navigation is evaluated serially against stable inputs. Contiguous batches can be
        // resized without moving any admission ahead of another ship's read.
        var proposals = new List<CargoWorkProposal>(reads.Count);
        int batchSize = _interactionSession?.InteractionExecution?.BatchSize ?? 128;
        foreach (CargoWorkRead[] batch in reads.Chunk(batchSize))
            foreach (CargoWorkRead read in batch) proposals.Add(EvaluateCargoWork(read, now));
        foreach (CargoWorkProposal proposal in proposals) CommitAutonomousCargo(proposal);
        RefreshAutonomousCargoWake();
    }

    /// <summary>Preserves freight precedence and existing orders, including cargo suspended by a scripted override.</summary>
    private AutonomousCargoShipCheckpoint? CargoAvailability(ShipId ship, ActorControlSnapshot control, AutonomousCargoShipCheckpoint? previous)
    {
        if (control.ActiveController.Kind != ActorControllerKind.Autonomous)
        {
            ShipOrderId? suspended = _orders.CaptureSuspended(ship).FirstOrDefault(order => order.Id == previous?.Commitment)?.Id;
            return CargoWorkState(ship, AutonomousCargoWaitReason.ControllerUnavailable,
                revision: previous?.SourceRevision ?? 0, commitment: suspended);
        }
        if (_economy?.HasActiveFreight(ship) == true) return CargoWorkState(ship, AutonomousCargoWaitReason.Freight);
        if (_orders.GetActive(ship) is { } active)
            return previous?.Commitment == active.Id ? CargoWorkState(ship, AutonomousCargoWaitReason.Collecting, previous.SourceRevision, active.Id)
                : CargoWorkState(ship, AutonomousCargoWaitReason.Busy);
        if (_movement.GetState(ship) is not ShipSpatialState.AtPosition) return CargoWorkState(ship, AutonomousCargoWaitReason.Busy);
        return FindBlockingCargoDirection(ship) is not null ? CargoWorkState(ship, AutonomousCargoWaitReason.BindingDirection) : null;
    }

    private PlanningDirectionSelection? FindBlockingCargoDirection(ShipId ship) => CaptureFactionDirections(ship).FirstOrDefault(direction =>
        direction.Direction.Terms is PlanningAssignmentDirection or PlanningConstraintDirection { Mode: PlanningConstraintMode.Require });

    /// <summary>Prepares executable plans once within the page's feasibility allowance and retains the existing order owner's motion contract.</summary>
    private CargoWorkProposal EvaluateCargoWork(CargoWorkRead read, SimulationTime now)
    {
        var (ship, control, scope, capacity, offset, revision) = read;
        var source = new CommandSource(CommandSourceKind.Autonomous, control.ActiveController.Id);
        InteractionSpatialReadView spatial = _movement.CaptureInteractionReadView(now, [ship.Id]);
        ulong pickupRange = CargoPickupRange(ship.Id);
        var plans = new Dictionary<EntityId, MoveOrderProposal>();
        AutonomousCargoSelectionPage page = AutonomousCargoSelection.EvaluatePage(scope, offset, capacity, cargo =>
        {
            MoveOrderEvaluation evaluation = EvaluateMove(source, new MoveShipCommand(ship.Id,
                new NavigationDestination.Position(cargo.Position), OrderPlacement.ReplaceAll));
            if (evaluation.Proposal is not { Plan: { } travel } prepared) return null;
            plans.Add(cargo.EntityId, prepared);
            return CargoCollectionAttemptOwner.InRange(spatial, ship.Id, cargo.Position, pickupRange)
                ? SimulationDuration.Zero : travel.TotalDuration;
        }, _cargoPolicy!);
        AutonomousCargoShipCheckpoint fallback = page.NextOffset is { } next && now.Milliseconds < ulong.MaxValue
            ? new(ship.Id, next, now.Add(new(1)), null, AutonomousCargoWaitReason.Searching, revision)
            : CargoWorkState(ship.Id, AutonomousCargoWaitReason.NoViableCargo, revision);
        return new(ship, control, fallback, page.Candidates.Select(candidate => (candidate.Cargo, plans[candidate.Cargo.EntityId])).ToArray());
    }

    /// <summary>Commits in stable ship order and allocates identifiers only for a candidate still eligible at admission.</summary>
    private void CommitAutonomousCargo(CargoWorkProposal proposal)
    {
        ShipId ship = proposal.Ship.Id;
        _autonomousCargo[ship] = proposal.State;
        if (proposal.Choices.Count == 0) return;
        ActorControlSnapshot control = _control.Capture(ship);
        AutonomousCargoShipCheckpoint? blocked = CargoAvailability(ship, control, null);
        if (control.Revision != proposal.Control.Revision || blocked is not null)
        {
            _autonomousCargo[ship] = blocked ?? CargoWorkState(ship, AutonomousCargoWaitReason.Waiting);
            _autonomousCargoNeedsBoundary = true;
            return;
        }
        PlayerCoverageBoundary coverage = CaptureCoverageBoundary(proposal.Ship.PrincipalId);
        foreach ((CargoObjectView cargo, MoveOrderProposal move) in proposal.Choices)
        {
            if (!coverage.Contains(cargo.Position) || _cargo!.CaptureObjectView(cargo.EntityId) != cargo
                || _lifecycle.GetRequiredCargo(ship).RemainingCapacity < cargo.UnitCapacityCost) continue;

            var command = new CollectCargoObjectCommand(ship, cargo.EntityId, OrderPlacement.ReplaceAll);
            _autonomousCargoCommands!.SubmitPrepared(CurrentTime, move.Source, command, envelope =>
                CompleteOrderCommand(CommitCargoAction(move, new ShipActionIntent.CollectObject(envelope.Sequence,
                    proposal.Ship.CargoInventoryId, cargo.EntityId, cargo.Position))));
            if (_orders.GetActive(ship) is not { } accepted)
                throw new InvalidOperationException("Autonomous cargo admission did not retain its accepted order.");
            _autonomousCargo[ship] = CargoWorkState(ship, AutonomousCargoWaitReason.Collecting, proposal.State.SourceRevision, accepted.Id);
            return;
        }
    }

    private static AutonomousCargoShipCheckpoint CargoWorkState(ShipId ship, AutonomousCargoWaitReason reason,
        ulong revision = 0, ShipOrderId? commitment = null) => new(ship, 0, null, commitment, reason, revision);

    /// <summary>Uses the same stable source scroll position after restore and invalidates it when visible cargo or ship inputs change.</summary>
    private static ulong CargoSourceRevision(IReadOnlyList<CargoObjectView> scope, ActorControlRevision control,
        ShipManeuverCapabilityRevision capability, SystemPosition origin, Quantity capacity)
    {
        ulong hash = 14695981039346656037UL;
        void Add(ulong value) => hash = unchecked((hash ^ value) * 1099511628211UL);
        Add(control.Value);
        Add(capability.Value);
        Add(origin.SystemId.Value);
        Add(unchecked((ulong)origin.Position.X.Units));
        Add(unchecked((ulong)origin.Position.Y.Units));
        Add(capacity.Units);
        foreach (CargoObjectView cargo in scope)
        {
            Add(cargo.EntityId.Value);
            Add(cargo.Quantity.Units);
        }
        return hash;
    }

    /// <summary>Keeps one coalesced event for the next page or for changes committed after this timestamp's decision.</summary>
    private void RefreshAutonomousCargoWake()
    {
        SimulationTime? next = _autonomousCargo.Values.Select(state => state.ContinueAt).Min();
        if (_autonomousCargoNeedsBoundary && CurrentTime.Milliseconds < ulong.MaxValue)
        {
            SimulationTime changedAt = CurrentTime.Add(new(1));
            if (next is null || changedAt < next) next = changedAt;
        }
        if (next is { } due) ScheduleAutonomousCargoWake(due);
    }

    private void ScheduleAutonomousCargoWake(SimulationTime when)
    {
        if (_autonomousCargoWake is { } existing && existing.Timestamp <= when) return;
        var payload = new GameEvent.AutonomousCargoSelection();
        try
        {
            _agenda.EnsureCreationCapacity(1);
            if (_autonomousCargoWake is { } pending && !_agenda.TryCancelExact(pending, default, payload))
                throw new InvalidOperationException("The pending autonomous cargo decision changed before replacement.");
            _autonomousCargoWake = _agenda.Schedule(when, EventPhase.Decision, default, payload);
        }
        catch
        {
            // A source may already have committed the change that requested this boundary.
            _isPoisoned = true;
            throw;
        }
    }

    private ScheduledEventDisposition CompleteAutonomousCargoWake(ScheduledEvent<GameEvent> scheduled)
    {
        if (_autonomousCargoWake != scheduled.Key || scheduled.Generation != default)
            return ScheduledEventDisposition.IgnoredMissingReference;
        _autonomousCargoWake = null;
        RefreshAutonomousCargoWake();
        return ScheduledEventDisposition.Applied;
    }
}
