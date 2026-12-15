namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    internal const string ManualMotionDomain = "manual-flight";
    private static readonly InteractionMotionOwner ManualMotionOwner = new(ManualMotionDomain, 1);
    private const int MillisecondsPerThrottleRange = 1000;
    private const ManualFlightInput ThrottleInputs = ManualFlightInput.Forward | ManualFlightInput.ReverseOrBrake;
    private const ManualFlightInput AllFlightInputs = ThrottleInputs
        | ManualFlightInput.TurnLeft | ManualFlightInput.TurnRight | ManualFlightInput.StrafeLeft
        | ManualFlightInput.StrafeRight | ManualFlightInput.FullStop;
    private CommandSource? _manualFlightPlayer;
    private ManualFlightState? _manualFlight;
    private bool _stopForManualFlightPause;

    internal ManualFlightLoss? LastManualFlightLoss { get; private set; }
    internal ManualFlightBoundaryStop? LastManualFlightBoundaryStop { get; private set; }

    internal void BindManualFlightPlayer(CommandSource source) => _manualFlightPlayer = source;

    /// <summary>Projects the current target at the simulation clock, including a partially completed adjustment interval.</summary>
    internal ManualFlightSnapshot? CaptureManualFlight() => _manualFlight is { } flight
        ? new(flight.ShipId, flight.Mode, CurrentThrottleTarget(flight, ResolveManeuverCapability(flight.ShipId)))
        {
            CruiseState = flight.CruiseState,
            CruiseElapsed = ManualCruiseElapsed(flight),
        }
        : null;

    /// <summary>Applies direct flight intent only from the session's exact player source.</summary>
    private GameplayCommandHandlingResult HandleManualFlight(GameplayCommandEnvelope envelope)
    {
        if (envelope.Source != _manualFlightPlayer)
            return new(CommandResult.Rejected(CommandRejectionCodes.InvalidSource, "Only the session player can fly manually."));

        return envelope.Command switch
        {
            TakeManualFlightControlCommand take => TakeManualFlight(take.ShipId, envelope.Source),
            ReleaseManualFlightControlCommand release when IsManualFlightShip(release.ShipId) => ReleaseManualFlight(),
            SetManualFlightModeCommand mode when IsManualFlightShip(mode.ShipId) && Enum.IsDefined(mode.Mode) => ChangeFlightMode(mode.Mode),
            SetManualFlightInputCommand input when IsManualFlightShip(input.ShipId) && (input.Input & ~AllFlightInputs) == 0 => ChangeFlightInput(input.Input),
            ToggleManualCruiseCommand cruise when IsManualFlightShip(cruise.ShipId) => ChangeManualCruise(),
            _ => new(CommandResult.Rejected(CommandRejectionCodes.InvalidState, "The action requires the currently piloted ship and valid flight controls.")),
        };
    }

    /// <summary>Claims a validated target before releasing the current ship, so a rejected switch preserves its control.</summary>
    private GameplayCommandHandlingResult TakeManualFlight(ShipId ship, CommandSource source)
    {
        if (IsManualFlightShip(ship)) return new(CommandResult.Accepted());
        if (_lifecycle.GetShip(ship)?.PrincipalId != PlayerObserverPrincipalId || !_control.Contains(ship))
            return new(CommandResult.Rejected(CommandRejectionCodes.InvalidSource, "The player must own the ship."));
        if (_control.Capture(ship) is { TemporaryOverride: not null } or { Revision.Value: > ulong.MaxValue - 2 }
            || _movement.GetState(ship) is ShipSpatialState.ConnectorTransit or ShipSpatialState.InteractionControlled
            || _movement.KinematicStateAt(ship, CurrentTime) is not { } state)
            return new(CommandResult.Rejected(CommandRejectionCodes.Conflict, "The ship cannot be taken over in its current state."));
        if (_manualFlight is { } current && !CanReleaseManualFlight(current.ShipId))
            return new(CommandResult.Rejected(CommandRejectionCodes.Conflict, "The current ship cannot release manual control."));

        var facts = new List<GameFactProposal>();
        var transitions = new List<ShipOrderTransition>();
        ShipSpatialState? oldMotion = _movement.GetState(ship);
        ManualFlightMode mode = _manualFlight?.Mode ?? ManualFlightMode.Momentary;
        EffectiveShipManeuverCapability capability = ResolveManeuverCapability(ship);
        ManualFlightState next = NewManualFlight(ship, mode, state, capability);
        AnalyticManeuverSegment? coastSample = oldMotion is ShipSpatialState.AnalyticManeuver coasting
            ? coasting.Maneuver.Plan.RadialSampleAt(CurrentTime)
            : null;
        (AnalyticManeuverSegment interval, SimulationTime? boundaryAt) = PrepareManualInterval(next, state, capability, coastSample);

        if (oldMotion is ShipSpatialState.Moving)
        {
            // The legacy linear path materializes before the analytic handoff.
            EndActiveLocalMotion(ship, LocalMotionEndReason.SuspendedByManualFlight, facts);
            state = RequireManualKinematics(ship);
            next = NewManualFlight(ship, mode, state, capability);
            (interval, boundaryAt) = PrepareManualInterval(next, state, capability);
        }
        var request = new InteractionMotionRequest(ship, interval, _movement.GetSpatialRevision(ship)!.Value);
        bool stopsNow = boundaryAt == CurrentTime;
        if (stopsNow ? !TryCommitStoppedManualMotion(request) : !TryHandoffInteractionMotions([request], ManualMotionOwner))
            return new(CommandResult.Rejected(CommandRejectionCodes.Conflict, "The ship's motion changed before manual control could take over."));

        if (oldMotion is ShipSpatialState.AnalyticManeuver analytic && _orders.GetActive(ship) is { } order)
        {
            LocalMotionSnapshot motion = Snapshot(analytic.Maneuver);
            facts.Add(PhysicalWorkEndedProposal(ship, motion.Id.Value,
                new ShipLocalMotionEndedFact(ship, motion, state.Position, CurrentTime, LocalMotionEndReason.SuspendedByManualFlight, order.Id)));
        }

        if (_manualFlight is not null) CommitManualRelease(transitions, facts);
        _orders.BeginOverride(ship, transitions, ShipOrderReason.SuspendedByManualFlight);
        _control.BeginManualFlight(ship, source);
        _manualFlight = next with { EnvelopeStopAt = boundaryAt };
        LastManualFlightLoss = null;
        LastManualFlightBoundaryStop = null;
        if (stopsNow) PublishManualBoundaryStop(_manualFlight, interval.Start.Position);
        AddOrderTransitionProposals(transitions, facts);
        return new(CommandResult.Accepted(), facts);
    }

    private ManualFlightState NewManualFlight(ShipId ship, ManualFlightMode mode, ShipKinematicState state,
        EffectiveShipManeuverCapability capability) => new(ship, mode, ManualFlightInput.None,
            mode == ManualFlightMode.Throttle ? ManualFlightMotion.ClampTargetForwardVelocity(ManualFlightMotion.ForwardVelocity(state), capability) : null,
            CurrentTime, false, false);

    /// <summary>Materializes manual movement, restores prior controller authority, and revalidates retained orders.</summary>
    private void CommitManualRelease(List<ShipOrderTransition> transitions, List<GameFactProposal> facts)
    {
        ShipId ship = _manualFlight!.ShipId;
        if (_movement.GetState(ship) is not ShipSpatialState.InteractionControlled motion)
            throw new InvalidOperationException("The active manual flight motion is missing at release.");
        // Resume a radial coast from the same exact state even though releasing ownership publishes rounded state.
        PreciseManeuverRemainder remainder = motion.Interval.EvaluatePrecise(CurrentTime).Remainder;
        if (!_movement.TryReleaseInteractionMotion(ship, ManualMotionOwner, _movement.GetSpatialRevision(ship)!.Value,
            CurrentTime, out _)) throw new InvalidOperationException("The active manual flight motion is missing at release.");
        _controlledMotionShips.Remove(ship);
        _manualFlight = null;
        LastManualFlightBoundaryStop = null;
        _orders.EndOverride(ship, ScriptedOverrideReleasePolicy.CancelOutstanding, transitions, ShipOrderReason.ResumingAfterManualFlight);
        _control.EndOverride(ship);
        StartOrContinueOrders(ship, transitions, facts, remainder);
        if (!_orders.HasActive(ship)) StartPassiveDrag(ship, remainder);
    }

    private GameplayCommandHandlingResult ReleaseManualFlight()
    {
        if (!CanReleaseManualFlight(_manualFlight!.ShipId))
            return new(CommandResult.Rejected(CommandRejectionCodes.Conflict, "The current ship cannot release manual control."));
        var facts = new List<GameFactProposal>();
        var transitions = new List<ShipOrderTransition>();
        CommitManualRelease(transitions, facts);
        AddOrderTransitionProposals(transitions, facts);
        return new(CommandResult.Accepted(), facts);
    }

    /// <summary>Starts a new input mode from the exact current motion without inheriting held actions.</summary>
    private GameplayCommandHandlingResult ChangeFlightMode(ManualFlightMode mode)
    {
        ManualFlightState flight = _manualFlight!;
        if (mode == flight.Mode) return new(CommandResult.Accepted());
        LastManualFlightBoundaryStop = null;
        CommitManualInterval(NewManualFlight(flight.ShipId, mode, RequireManualKinematics(flight.ShipId),
            ResolveManeuverCapability(flight.ShipId)) with
        {
            CruiseState = flight.CruiseState,
            CruiseStartedAt = flight.CruiseStartedAt,
        });
        return new(CommandResult.Accepted());
    }

    /// <summary>Latches momentary S at the press edge and maintains the full-stop request until superseded by throttle input.</summary>
    private GameplayCommandHandlingResult ChangeFlightInput(ManualFlightInput input)
    {
        ManualFlightState flight = _manualFlight!;
        if (input == flight.Input) return new(CommandResult.Accepted());
        if (input != ManualFlightInput.None) LastManualFlightBoundaryStop = null;
        if (flight.CruiseState != ManualCruiseState.Off)
        {
            ChangeManualCruiseInput(flight, input);
            return new(CommandResult.Accepted());
        }
        long? target = CurrentThrottleTarget(flight, ResolveManeuverCapability(flight.ShipId));
        bool brake = flight.Mode == ManualFlightMode.Momentary && input.HasFlag(ManualFlightInput.ReverseOrBrake)
            && (flight.Input.HasFlag(ManualFlightInput.ReverseOrBrake)
                ? flight.MomentaryBrake : ManualFlightMotion.ForwardVelocity(RequireManualKinematics(flight.ShipId)) > 0);
        bool fullStopPressed = input.HasFlag(ManualFlightInput.FullStop) && !flight.Input.HasFlag(ManualFlightInput.FullStop);
        ManualFlightInput suppressed = flight.SuppressedThrottleInputs & input;
        if (fullStopPressed && target.HasValue) suppressed |= input & ThrottleInputs;
        bool newAdjustment = (input & ~flight.Input & ThrottleInputs & ~suppressed) != 0;
        bool fullStop = target.HasValue && (fullStopPressed || flight.FullStop && !newAdjustment);
        CommitManualInterval(flight with
        {
            Input = input,
            TargetVelocity = fullStop ? 0 : target,
            AdjustedAt = CurrentTime,
            MomentaryBrake = brake,
            FullStop = fullStop,
            SuppressedThrottleInputs = suppressed,
        });
        return new(CommandResult.Accepted());
    }

    /// <summary>Renews each elapsed input interval from its precise end even when the caller advances in larger chunks.</summary>
    private void RenewManualFlightIfDue()
    {
        if (_manualFlight is not { } flight || _movement.GetState(flight.ShipId) is not ShipSpatialState.InteractionControlled motion
            || motion.Interval.EndsAt != CurrentTime) return;
        if (flight.FullStop && RequireManualKinematics(flight.ShipId).Velocity == ShipVelocity.Zero)
            flight = flight with { FullStop = false };
        CommitManualInterval(flight);
    }

    /// <summary>Publishes coordinate stops and cruise transitions even when the sample ends at the advance target.</summary>
    private void CompleteManualFlightBoundaryIfDue()
    {
        if (_manualFlight is not { } flight) return;
        if (flight.EnvelopeStopAt != CurrentTime)
        {
            if (flight.CruiseState is ManualCruiseState.Armed or ManualCruiseState.Dropout)
                RenewManualFlightIfDue();
            return;
        }
        var motion = (ShipSpatialState.InteractionControlled)_movement.GetState(flight.ShipId)!;
        (ShipKinematicState state, PreciseManeuverRemainder remainder) = motion.Interval.EvaluatePrecise(CurrentTime);
        var request = new InteractionMotionRequest(flight.ShipId, StationaryManualInterval(state, remainder),
            _movement.GetSpatialRevision(flight.ShipId)!.Value);
        if (!TryCommitStoppedManualMotion(request))
            throw new InvalidOperationException("The controlled ship no longer owns its prepared coordinate stop.");
        PublishManualBoundaryStop(flight, state.Position);
    }

    /// <summary>Replaces only the current owner's interval, retaining sub-coordinate continuity across samples.</summary>
    private void CommitManualInterval(ManualFlightState flight)
    {
        ShipId ship = flight.ShipId;
        var motion = (ShipSpatialState.InteractionControlled)_movement.GetState(ship)!;
        EffectiveShipManeuverCapability capability = ResolveManeuverCapability(ship);
        ShipKinematicState state = RequireManualKinematics(ship);
        flight = AdvanceManualCruisePhase(flight, state, capability);
        (AnalyticManeuverSegment interval, SimulationTime? boundaryAt) = PrepareManualInterval(flight, state,
            capability, motion.Interval);
        SpatialRevision revision = _movement.GetSpatialRevision(ship)!.Value;
        bool stopsNow = boundaryAt == CurrentTime;
        if (stopsNow ? !TryCommitStoppedManualMotion(new(ship, interval, revision))
            : !_movement.TryCommitInteractionMotion(ship, ManualMotionOwner, interval, revision, CurrentTime))
            throw new InvalidOperationException("The active manual flight interval no longer belongs to the player.");
        _manualFlight = flight with { EnvelopeStopAt = boundaryAt };
        if (stopsNow) PublishManualBoundaryStop(_manualFlight, interval.Start.Position);
    }

    /// <summary>Clips each swept interval before any out-of-range position can enter movement or observation.</summary>
    private (AnalyticManeuverSegment Interval, SimulationTime? BoundaryAt) PrepareManualInterval(ManualFlightState flight,
        ShipKinematicState state, EffectiveShipManeuverCapability capability, AnalyticManeuverSegment? previous = null)
    {
        AnalyticManeuverSegment interval = flight.CruiseState == ManualCruiseState.Off
            ? ManualFlightMotion.PlanInterval(CurrentTime, state, capability, flight.Input,
                CurrentThrottleTarget(flight, capability), flight.MomentaryBrake || flight.FullStop, previous)
            : PlanManualCruiseInterval(CurrentTime, flight, state, capability, previous);
        SimulationTime? boundary = ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(interval);
        if (boundary is not { } stop) return (interval, null);
        if (stop == CurrentTime) return (StationaryManualInterval(state, interval.StartRemainder ?? PreciseManeuverRemainder.Zero), stop);

        return (new AnalyticManeuverSegment(CurrentTime, stop, state, interval.Acceleration, interval.AngularRate)
        {
            StartRemainder = interval.StartRemainder,
        }, stop);
    }

    /// <summary>Clears exact linear velocity while preserving fractional position and heading at the coordinate limit.</summary>
    private AnalyticManeuverSegment StationaryManualInterval(ShipKinematicState state, PreciseManeuverRemainder remainder) =>
        new(CurrentTime, CurrentTime.Add(ManualFlightMotion.SampleDuration), state with { Velocity = ShipVelocity.Zero },
            ShipAcceleration.Zero, ShipAngularRate.Zero)
        {
            StartRemainder = new PreciseManeuverRemainder(remainder.PositionX, remainder.PositionY, 0, 0, remainder.Heading),
        };

    /// <summary>Uses the exclusive movement handoff for the single authorized velocity reset at a coordinate stop.</summary>
    private bool TryCommitStoppedManualMotion(InteractionMotionRequest request)
    {
        if (!_movement.TryHandoffStoppedInteractionMotion(request, ManualMotionOwner, CurrentTime, _agenda,
            static item => new GameEvent.SpatialMovement(item))) return false;
        _controlledMotionShips.Add(request.ShipId);
        return true;
    }

    /// <summary>Requests a pause without releasing control or retaining inputs that could push outward again.</summary>
    private void PublishManualBoundaryStop(ManualFlightState flight, SystemPosition position)
    {
        _manualFlight = new(flight.ShipId, flight.Mode, ManualFlightInput.None,
            flight.Mode == ManualFlightMode.Throttle ? 0 : null, CurrentTime, false, false);
        LastManualFlightBoundaryStop = new(flight.ShipId, position, CurrentTime);
        _stopForManualFlightPause = true;
    }

    /// <summary>Adjusts the same fraction of each ship's speed range per simulated second of ordinary flight.</summary>
    private long? CurrentThrottleTarget(ManualFlightState flight, EffectiveShipManeuverCapability capability)
    {
        if (flight.TargetVelocity is not { } target) return null;
        if (flight.FullStop) return 0;
        if (flight.CruiseState != ManualCruiseState.Off) return target;
        ManualFlightInput effective = flight.Input & ~flight.SuppressedThrottleInputs;
        int direction = (effective.HasFlag(ManualFlightInput.Forward) ? 1 : 0)
            - (effective.HasFlag(ManualFlightInput.ReverseOrBrake) ? 1 : 0);
        ulong elapsed = CurrentTime.Milliseconds - flight.AdjustedAt.Milliseconds;
        // Restored legacy targets remain exact until the pilot chooses to change them.
        if (direction == 0 || elapsed == 0) return target;
        Int128 adjusted = (Int128)target
            + direction * (Int128)RadialFlightCapability.From(capability).OrdinaryEquilibrium * elapsed / MillisecondsPerThrottleRange;
        return ManualFlightMotion.ClampTargetForwardVelocity((long)Int128.Clamp(adjusted, long.MinValue, long.MaxValue), capability);
    }

    private ShipKinematicState RequireManualKinematics(ShipId ship) => _movement.KinematicStateAt(ship, CurrentTime)
        ?? throw new InvalidOperationException("The manual flight ship has no local kinematic state.");

    private bool IsManualFlightShip(ShipId ship) => _manualFlight?.ShipId == ship;

    private bool CanReleaseManualFlight(ShipId ship) => _movement.GetState(ship) is ShipSpatialState.InteractionControlled motion
        && motion.Owner == ManualMotionOwner && _movement.GetSpatialRevision(ship) is { Value: < ulong.MaxValue }
        && _control.Capture(ship).Revision.Value < ulong.MaxValue;

    /// <summary>Captures the throttle setting, durable stop request and cruise phase without replaying hardware state after load.</summary>
    internal ManualFlightCheckpoint? CaptureManualFlightCheckpoint() => _manualFlight is { } flight
        ? new(flight.ShipId, flight.Mode, CurrentThrottleTarget(flight, ResolveManeuverCapability(flight.ShipId)), flight.FullStop)
        {
            Cruise = flight.CruiseState == ManualCruiseState.Off ? null : new(flight.CruiseState, flight.CruiseStartedAt),
        }
        : null;

    /// <summary>Joins motion and control ownership before neutralizing held input at the unchanged checkpoint time.</summary>
    internal CheckpointValidationFailure? RestoreManualFlightCheckpoint(GameSessionCheckpoint checkpoint, CommandSource source)
    {
        const string path = "$.checkpoint.manualFlight";
        SpatialActorCheckpoint[] motionOwners = checkpoint.Movement.Actors.Where(actor =>
            actor.State is ShipSpatialStateCheckpoint.InteractionControlled motion && motion.Owner.DomainKind == ManualMotionDomain).ToArray();
        ActorControlCheckpoint[] controllers = checkpoint.Control.Actors.OfType<ActorControlCheckpoint>().Where(actor =>
            actor.TemporaryOverride is { Kind: ActorControllerKind.Player }).ToArray();
        if (checkpoint.ManualFlight is not { } flight)
            return motionOwners.Length == 0 && controllers.Length == 0 ? null
                : new(path, "Manual flight control and motion require a continuation checkpoint.");

        if (motionOwners.Length != 1 || motionOwners[0].ShipId != flight.ShipId
            || motionOwners[0].State is not ShipSpatialStateCheckpoint.InteractionControlled owned || owned.Owner != ManualMotionOwner
            || controllers.Length != 1 || controllers[0].ShipId != flight.ShipId
            || controllers[0].TemporaryOverride?.Matches(source) != true
            || _lifecycle.GetShip(flight.ShipId)?.PrincipalId != PlayerObserverPrincipalId
            || !Enum.IsDefined(flight.Mode) || (flight.Mode == ManualFlightMode.Throttle) != flight.TargetVelocityMillimetersPerSecond.HasValue
            || flight.FullStop && flight.TargetVelocityMillimetersPerSecond != 0
            || !IsValidManualCruiseCheckpoint(flight))
            return new(path, "Manual flight mode, ship, and ownership are inconsistent with the saved world.");

        long? target = flight.TargetVelocityMillimetersPerSecond;
        EffectiveShipManeuverCapability capability = ResolveManeuverCapability(flight.ShipId);
        // Before radial drag, reverse targets used the symmetric authored speed range.
        if (target is { } value && Int128.Abs(value) > capability.MaximumSubCruiseSpeed.MillimetersPerSecond
            && value != ManualFlightMotion.ClampTargetForwardVelocity(value, capability))
            return new(path, "The throttle target is outside the controlled ship's speed range.");
        try
        {
            var restored = new ManualFlightState(flight.ShipId, flight.Mode, ManualFlightInput.None, target, CurrentTime, false, flight.FullStop,
                CruiseState: flight.Cruise?.State ?? ManualCruiseState.Off, CruiseStartedAt: flight.Cruise?.StartedAt);
            if (CanRetainManualCruiseSample(restored, owned.Interval, capability))
                _manualFlight = restored;
            else
                CommitManualInterval(restored);
            _controlledMotionShips.Add(flight.ShipId);
            return null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException)
        {
            return new(path, error.Message);
        }
    }

    /// <summary>Ends a removed ship's control at the same boundary that committed the removal.</summary>
    private void RecordManualFlightLoss(ShipId ship, SystemPosition position, string reason)
    {
        _manualFlight = null;
        _controlledMotionShips.Remove(ship);
        LastManualFlightLoss = new(ship, position, reason);
        _stopForManualFlightPause = true;
    }

    private sealed record ManualFlightState(ShipId ShipId, ManualFlightMode Mode, ManualFlightInput Input,
        long? TargetVelocity, SimulationTime AdjustedAt, bool MomentaryBrake, bool FullStop,
        ManualFlightInput SuppressedThrottleInputs = ManualFlightInput.None, SimulationTime? EnvelopeStopAt = null,
        ManualCruiseState CruiseState = ManualCruiseState.Off, SimulationTime? CruiseStartedAt = null);
}
