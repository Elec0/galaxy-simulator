namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    /// <summary>Admits one ordinary move using live evaluation or the ready result of a captured move.</summary>
    private GameplayCommandHandlingResult HandleMove(
        CommandSource source,
        MoveShipCommand command,
        PreparedMove? prepared)
    {
        MoveOrderEvaluation evaluation = prepared is null ? EvaluateMove(source, command) : prepared.Evaluation;
        if (evaluation.Rejection is { } rejection)
        {
            return new GameplayCommandHandlingResult(rejection);
        }

        var transitions = new List<ShipOrderTransition>();
        var factProposals = new List<GameFactProposal>();
        MoveOrderProposal proposal = evaluation.Proposal
            ?? throw new InvalidOperationException(
                "Accepted move-order evaluation produced no proposal.");
        PreparedLinkedRoute? extension = prepared?.Extension;
        if (prepared is null && proposal.FlyThroughPrevious && !IsManualFlightShip(proposal.ShipId)
            && !TryPrepareLinkedAppend(proposal, out extension))
        {
            return new GameplayCommandHandlingResult(UnreachableLinkedMove());
        }
        CommitMove(proposal, transitions, factProposals, extension, prepared?.InitialRoute);
        AddOrderTransitionProposals(transitions, factProposals);
        return new GameplayCommandHandlingResult(
            CommandResult.Accepted(),
            factProposals);
    }

    /// <summary>
    /// Commits one group move only after every member has passed the shared
    /// stable-state preflight, preserving all-or-nothing replacement behavior.
    /// </summary>
    private GameplayCommandHandlingResult HandleGroupMove(
        CommandSource source,
        MoveShipGroupCommand command,
        GroupMoveWork? prepared = null)
    {
        GroupMoveOrderEvaluation evaluation = prepared?.Evaluation ?? EvaluateGroupMove(source, command);
        if (evaluation.Rejection is { } rejection)
        {
            return new GameplayCommandHandlingResult(rejection);
        }

        var transitions = new List<ShipOrderTransition>();
        var factProposals = new List<GameFactProposal>();
        IReadOnlyList<MoveOrderProposal> proposals = evaluation.Proposals
            ?? throw new InvalidOperationException(
                "Accepted group move evaluation produced no proposals.");

        // Commit only after every member has read the same state. Evaluating
        // during this loop would turn a rejected one-shot command into a
        // partial replacement of earlier members' work.
        for (int index = 0; index < proposals.Count; index++)
        {
            CommitMove(proposals[index], transitions, factProposals, preparedRoute: prepared?.Routes[index]);
        }

        AddOrderTransitionProposals(transitions, factProposals);
        return new GameplayCommandHandlingResult(
            CommandResult.Accepted(),
            factProposals);
    }

    /// <summary>
    /// Applies an already-preflighted move proposal and buffers its domain
    /// effects. It must not revalidate controller or route state because a
    /// group command commits all members against one earlier stable view.
    /// </summary>
    private void CommitMove(
        MoveOrderProposal proposal,
        List<ShipOrderTransition> transitions,
        List<GameFactProposal> factProposals,
        PreparedLinkedRoute? extension = null,
        PreparedLocalRoute? preparedRoute = null)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(transitions);
        ArgumentNullException.ThrowIfNull(factProposals);
        ShipOrder order = _orders.Create(
            proposal.Source,
            proposal.Destination,
            proposal.RequestedHeading,
            proposal.Action,
            proposal.FlyThroughPrevious);
        if (IsManualFlightShip(proposal.ShipId))
        {
            _orders.PlaceManualFlightOrder(proposal.ShipId, order, proposal.Placement, transitions);
            return;
        }

        switch (proposal.Placement)
        {
            case OrderPlacement.ReplaceAll:
                bool dropsOut = _movement.GetState(proposal.ShipId) is ShipSpatialState.AnalyticManeuver
                    { Maneuver.CurrentPhase.Kind: ManeuverPhaseKind.CruiseTravel or ManeuverPhaseKind.CruiseDropoutBrake };
                PreciseManeuverRemainder remainder = EndActiveLocalMotion(
                    proposal.ShipId,
                    LocalMotionEndReason.ReplacedByCommand,
                    factProposals);
                _orders.ReplaceAll(
                    proposal.ShipId,
                    order,
                    transitions);
                if (proposal.Plan is { } replacementPlan)
                {
                    _orders.SetPlan(
                        proposal.ShipId,
                        order.Id,
                        replacementPlan,
                        transitions);
                }

                StartOrContinueOrders(
                    proposal.ShipId,
                    transitions,
                    factProposals,
                    remainder,
                    dropsOut,
                    preparedRoute);
                break;
            case OrderPlacement.Append:
                bool becameActive = _orders.Append(
                    proposal.ShipId,
                    order,
                    transitions);
                if (becameActive)
                {
                    // Orderless radial coast still owns a physical schedule until the newly active move takes over.
                    PreciseManeuverRemainder coastingRemainder = EndActiveLocalMotion(
                        proposal.ShipId, LocalMotionEndReason.ReplacedByCommand, factProposals);
                    if (proposal.Plan is { } appendedPlan)
                    {
                        _orders.SetPlan(
                            proposal.ShipId,
                            order.Id,
                            appendedPlan,
                            transitions);
                    }

                    StartOrContinueOrders(
                        proposal.ShipId,
                        transitions,
                        factProposals,
                        coastingRemainder,
                        preparedRoute: preparedRoute);
                }
                else if (extension is { } linked)
                {
                    ShipOrder prior = _orders.GetActive(proposal.ShipId)!;
                    EndActiveLocalMotion(proposal.ShipId, LocalMotionEndReason.ReplacedByCommand, factProposals);
                    // The hypothetical append has no ID until admission allocates the order.
                    ShipOrderId[] successors = linked.Successors.Select(id => id.Value == 0 ? order.Id : id).ToArray();
                    StartTerminalManeuver(proposal.ShipId, prior, linked.Plan, linked.WaypointIndices, factProposals, successors);
                }

                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported order placement {proposal.Placement}.");
        }
    }

    /// <summary>
    /// Evaluates and commits one ordinary order cancellation through the
    /// per-ship lifecycle, including active-motion materialization when needed.
    /// </summary>
    private GameplayCommandHandlingResult HandleCancel(
        CommandSource source,
        CancelShipOrderCommand command)
    {
        CancelOrderEvaluation evaluation = EvaluateCancel(source, command);
        if (evaluation.Rejection is { } rejection)
        {
            return new GameplayCommandHandlingResult(rejection);
        }

        var transitions = new List<ShipOrderTransition>();
        var factProposals = new List<GameFactProposal>();
        CancelOrderProposal proposal = evaluation.Proposal
            ?? throw new InvalidOperationException(
                "Accepted cancel-order evaluation produced no proposal.");
        CommitCancellation(proposal, transitions, factProposals);
        AddOrderTransitionProposals(transitions, factProposals);
        return new GameplayCommandHandlingResult(
            CommandResult.Accepted(),
            factProposals);
    }

    /// <summary>
    /// Cancels every eligible selected current order after shared preflight;
    /// idle selected members remain deliberate no-ops.
    /// </summary>
    private GameplayCommandHandlingResult HandleGroupCancel(
        CommandSource source,
        CancelShipGroupCommand command)
    {
        GroupCancelOrderEvaluation evaluation = EvaluateGroupCancel(source, command);
        if (evaluation.Rejection is { } rejection)
        {
            return new GameplayCommandHandlingResult(rejection);
        }

        var transitions = new List<ShipOrderTransition>();
        var factProposals = new List<GameFactProposal>();
        IReadOnlyList<CancelOrderProposal> proposals = evaluation.Proposals
            ?? throw new InvalidOperationException(
                "Accepted group cancellation evaluation produced no proposals.");
        foreach (CancelOrderProposal proposal in proposals)
        {
            CommitCancellation(proposal, transitions, factProposals);
        }

        AddOrderTransitionProposals(transitions, factProposals);
        return new GameplayCommandHandlingResult(
            CommandResult.Accepted(),
            factProposals);
    }

    /// <summary>
    /// Cancels an already-resolved current or queued order, buffering its
    /// physical and lifecycle effects. Group cancellation supplies only active
    /// proposals, while individual cancellation may also supply queued work.
    /// </summary>
    private void CommitCancellation(
        CancelOrderProposal proposal,
        List<ShipOrderTransition> transitions,
        List<GameFactProposal> factProposals)
    {
        ArgumentNullException.ThrowIfNull(transitions);
        ArgumentNullException.ThrowIfNull(factProposals);
        bool changesLinkedRoute = !proposal.WasActive
            && _orders.GetActive(proposal.ShipId)?.LinkedMoveOrders.Contains(proposal.OrderId) == true;
        bool dropCruise = changesLinkedRoute && _movement.GetState(proposal.ShipId) is ShipSpatialState.AnalyticManeuver
            { Maneuver.CurrentPhase.Kind: ManeuverPhaseKind.CruiseTravel or ManeuverPhaseKind.CruiseDropoutBrake };
        PreciseManeuverRemainder remainder = proposal.WasActive || changesLinkedRoute
            ? EndActiveLocalMotion(
                proposal.ShipId,
                changesLinkedRoute ? LocalMotionEndReason.ReplacedByCommand : LocalMotionEndReason.CancelledByCommand,
                factProposals)
            : default;

        CancelOrderDisposition disposition =
            _orders.Cancel(
                proposal.ShipId,
                proposal.OrderId,
                transitions);
        if (disposition == CancelOrderDisposition.Missing)
        {
            throw new InvalidOperationException(
                $"Evaluated order {proposal.OrderId} disappeared before commit.");
        }

        if (disposition == CancelOrderDisposition.Active || changesLinkedRoute)
        {
            if (_orders.GetActive(proposal.ShipId) is not null)
            {
                StartOrContinueOrders(
                    proposal.ShipId,
                    transitions,
                    factProposals,
                    remainder,
                    dropCruise);
            }
            else
            {
                StartPassiveDrag(proposal.ShipId, remainder);
            }
        }
    }

    private MoveOrderEvaluation EvaluateMove(
        CommandSource source,
        MoveShipCommand command)
    {
        if ((!IsManualFlightShip(command.ShipId) || source != _manualFlightPlayer)
            && RejectIneligible(command.ShipId, source) is { } rejection)
        {
            return new MoveOrderEvaluation(null, rejection);
        }

        SystemPosition? origin = _movement.PositionAt(
            command.ShipId,
            CurrentTime);
        if (origin is null)
        {
            if (_movement.GetState(command.ShipId)
                is not ShipSpatialState.ConnectorTransit)
            {
                throw new InvalidOperationException(
                    $"Controlled ship {command.ShipId} has no spatial state.");
            }

            return new MoveOrderEvaluation(
                new MoveOrderProposal(
                    command.ShipId,
                    source,
                    command.Destination,
                    command.Placement,
                    command.RequestedHeading,
                    null,
                    FlyThroughPrevious: command.FlyThroughPrevious),
                null);
        }

        NavigationPlanResult result = Plan(
            command.ShipId,
            origin.Value,
            command.Destination);
        if (result is NavigationPlanResult.Unreachable unreachable)
        {
            return new MoveOrderEvaluation(
                null,
                CommandResult.Rejected(
                    CommandRejectionCodes.InvalidState,
                    $"Destination is unreachable: {unreachable.Reason}."));
        }

        TravelPlan plan = ((NavigationPlanResult.Planned)result).Plan;
        ValidateExecutablePlan(origin.Value, command.Destination, plan);
        return new MoveOrderEvaluation(
            new MoveOrderProposal(
                command.ShipId,
                source,
                command.Destination,
                command.Placement,
                command.RequestedHeading,
                plan,
                FlyThroughPrevious: command.FlyThroughPrevious),
            null);
    }

    /// <summary>
    /// Resolves every group member before mutation so a stale, uncontrolled, or
    /// unreachable member rejects the complete one-shot move.
    /// </summary>
    private GroupMoveOrderEvaluation EvaluateGroupMove(
        CommandSource source,
        MoveShipGroupCommand command)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(command);
        IReadOnlyList<SystemPosition> destinations = _groupMoveFormationResolver.Resolve(
            command.ShipIds,
            command.Destination);
        if (destinations.Count != command.ShipIds.Count)
        {
            return new GroupMoveOrderEvaluation(null, InvalidGroupFormation());
        }

        var proposals = new List<MoveOrderProposal>(command.ShipIds.Count);
        for (int index = 0; index < command.ShipIds.Count; index++)
        {
            MoveOrderEvaluation member = EvaluateGroupMoveMember(source, command.ShipIds[index], destinations[index]);
            if (member.Rejection is { } rejection)
            {
                return new GroupMoveOrderEvaluation(null, rejection);
            }

            proposals.Add(member.Proposal
                ?? throw new InvalidOperationException(
                    "Accepted group move member evaluation produced no proposal."));
        }

        return new GroupMoveOrderEvaluation(proposals, null);
    }

    /// <summary>Applies the ordinary move preflight and identifies the member when rejecting a whole group.</summary>
    private MoveOrderEvaluation EvaluateGroupMoveMember(CommandSource source, ShipId ship, SystemPosition destination)
    {
        MoveOrderEvaluation member = EvaluateMove(source,
            new MoveShipCommand(ship, new NavigationDestination.Position(destination), OrderPlacement.ReplaceAll));
        return member.Rejection is { } rejection
            ? new MoveOrderEvaluation(null, CommandResult.Rejected(rejection.RejectionCode ?? CommandRejectionCodes.InvalidState,
                $"Group move rejected for ship {ship}: {rejection.Reason}"))
            : member;
    }

    private CancelOrderEvaluation EvaluateCancel(
        CommandSource source,
        CancelShipOrderCommand command)
    {
        if (RejectIneligible(command.ShipId, source) is { } rejection)
        {
            return new CancelOrderEvaluation(null, rejection);
        }

        if (!_orders.Contains(command.ShipId, command.OrderId))
        {
            return new CancelOrderEvaluation(
                null,
                CommandResult.Rejected(
                    CommandRejectionCodes.OrderNotFound,
                    $"Ship {command.ShipId} has no active or queued order {command.OrderId}."));
        }

        return new CancelOrderEvaluation(
            new CancelOrderProposal(
                command.ShipId,
                command.OrderId,
                _orders.IsActive(command.ShipId, command.OrderId)),
            null);
    }

    /// <summary>
    /// Validates every selected ship before collecting its current order. Idle
    /// members deliberately contribute no proposal after the shared admission
    /// succeeds, so they are no-ops rather than partial cancellation failures.
    /// </summary>
    private GroupCancelOrderEvaluation EvaluateGroupCancel(
        CommandSource source,
        CancelShipGroupCommand command)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(command);
        var proposals = new List<CancelOrderProposal>();
        foreach (ShipId shipId in command.ShipIds)
        {
            if (RejectIneligible(shipId, source) is { } rejection)
            {
                return new GroupCancelOrderEvaluation(
                    null,
                    CommandResult.Rejected(
                        rejection.RejectionCode
                            ?? CommandRejectionCodes.InvalidState,
                        $"Group cancellation rejected for ship {shipId}: {rejection.Reason}"));
            }

            ShipOrder? active = _orders.GetActive(shipId);
            if (active is not null)
            {
                proposals.Add(new CancelOrderProposal(shipId, active.Id, WasActive: true));
            }
        }

        return new GroupCancelOrderEvaluation(proposals, null);
    }

    private GameplayCommandHandlingResult HandleBeginOverride(
        CommandSource source,
        BeginScriptedOverrideCommand command)
    {
        BeginOverrideEvaluation evaluation = EvaluateBeginOverride(
            source,
            command);
        if (evaluation.Rejection is { } rejection)
        {
            return new GameplayCommandHandlingResult(rejection);
        }

        BeginOverrideProposal proposal = evaluation.Proposal
            ?? throw new InvalidOperationException(
                "Accepted begin-override evaluation produced no proposal.");
        var transitions = new List<ShipOrderTransition>();
        var factProposals = new List<GameFactProposal>();
        EndActiveLocalMotion(
            proposal.ShipId,
            LocalMotionEndReason.SuspendedByScriptedOverride,
            factProposals);
        _orders.BeginOverride(proposal.ShipId, transitions);
        _control.BeginOverride(
            proposal.ShipId,
            proposal.Source,
            proposal.Reason);
        AddOrderTransitionProposals(transitions, factProposals);
        return new GameplayCommandHandlingResult(
            CommandResult.Accepted(),
            factProposals);
    }

    private GameplayCommandHandlingResult HandleEndOverride(
        CommandSource source,
        EndScriptedOverrideCommand command)
    {
        EndOverrideEvaluation evaluation = EvaluateEndOverride(source, command);
        if (evaluation.Rejection is { } rejection)
        {
            return new GameplayCommandHandlingResult(rejection);
        }

        EndOverrideProposal proposal = evaluation.Proposal
            ?? throw new InvalidOperationException(
                "Accepted end-override evaluation produced no proposal.");
        var transitions = new List<ShipOrderTransition>();
        var factProposals = new List<GameFactProposal>();
        PreciseManeuverRemainder remainder = EndActiveLocalMotion(
            proposal.ShipId,
            LocalMotionEndReason.ScriptedOverrideEnded,
            factProposals);
        _orders.EndOverride(
            proposal.ShipId,
            proposal.ReleasePolicy,
            transitions);
        _control.EndOverride(proposal.ShipId);
        StartOrContinueOrders(
            proposal.ShipId,
            transitions,
            factProposals,
            remainder);
        AddOrderTransitionProposals(transitions, factProposals);
        return new GameplayCommandHandlingResult(
            CommandResult.Accepted(),
            factProposals);
    }

    /// <summary>Preserves override authorization failures and rejects controlled ownership before any order or control mutation.</summary>
    private BeginOverrideEvaluation EvaluateBeginOverride(
        CommandSource source,
        BeginScriptedOverrideCommand command)
    {
        ActorOverrideValidation validation = _control.ValidateBeginOverride(
            command.ShipId,
            source,
            command.ExpectedRevision);
        CommandResult? rejection = RejectInvalidOverride(
            validation,
            command.ShipId) ?? RejectControlledMotion(command.ShipId);
        return rejection is null
            ? new BeginOverrideEvaluation(
                new BeginOverrideProposal(
                    command.ShipId,
                    source,
                    command.Reason),
                null)
            : new BeginOverrideEvaluation(null, rejection);
    }

    /// <summary>Requires explicit motion release before ending an override or resuming suspended navigation.</summary>
    private EndOverrideEvaluation EvaluateEndOverride(
        CommandSource source,
        EndScriptedOverrideCommand command)
    {
        ActorOverrideValidation validation = _control.ValidateEndOverride(
            command.ShipId,
            source,
            command.ExpectedRevision);
        CommandResult? rejection = RejectInvalidOverride(
            validation,
            command.ShipId) ?? RejectControlledMotion(command.ShipId);
        return rejection is null
            ? new EndOverrideEvaluation(
                new EndOverrideProposal(
                    command.ShipId,
                    command.ReleasePolicy),
                null)
            : new EndOverrideEvaluation(null, rejection);
    }

    /// <summary>
    /// Advances one active order until it either completes, waits for transit,
    /// or publishes exactly one bound physical movement schedule.
    /// </summary>

}
