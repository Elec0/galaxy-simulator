namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    private const ManualFlightInput SteeringInputs = ManualFlightInput.TurnLeft | ManualFlightInput.TurnRight;

    /// <summary>Arms full forward thrust, cancels arming, or enters drag-only dropout.</summary>
    private GameplayCommandHandlingResult ChangeManualCruise()
    {
        ManualFlightState flight = _manualFlight!;
        if (flight.CruiseState == ManualCruiseState.Dropout) return new(CommandResult.Accepted());

        LastManualFlightBoundaryStop = null;
        ManualFlightState next = flight.CruiseState switch
        {
            ManualCruiseState.Off => flight with
            {
                CruiseState = ManualCruiseState.Armed,
                TargetVelocity = CurrentThrottleTarget(flight, ResolveManeuverCapability(flight.ShipId)),
                AdjustedAt = CurrentTime,
                FullStop = false,
            },
            ManualCruiseState.Armed => ResumeOrdinaryFlight(flight, RequireManualKinematics(flight.ShipId)),
            _ => flight with { CruiseState = ManualCruiseState.Dropout, CruiseStartedAt = null },
        };

        CommitManualInterval(next);
        return new(CommandResult.Accepted());
    }

    /// <summary>Retains held keys for ordinary flight and queues throttle-mode X after any required dropout.</summary>
    private void ChangeManualCruiseInput(ManualFlightState flight, ManualFlightInput input)
    {
        ManualFlightState next = flight with { Input = input, SuppressedThrottleInputs = flight.SuppressedThrottleInputs & input };
        bool fullStopPressed = flight.Mode == ManualFlightMode.Throttle && input.HasFlag(ManualFlightInput.FullStop)
            && !flight.Input.HasFlag(ManualFlightInput.FullStop);
        if (fullStopPressed)
        {
            next = next with
            {
                CruiseState = flight.CruiseState == ManualCruiseState.Armed ? ManualCruiseState.Off : ManualCruiseState.Dropout,
                CruiseStartedAt = null,
                TargetVelocity = 0,
                AdjustedAt = CurrentTime,
                FullStop = true,
                SuppressedThrottleInputs = input & ThrottleInputs,
            };
        }

        // An ignored translational key cannot move the midpoint of a committed cruise sample.
        if (flight.CruiseState != next.CruiseState || (flight.Input & SteeringInputs) != (input & SteeringInputs))
            CommitManualInterval(next);
        else
            _manualFlight = next;
    }

    /// <summary>Checks the 90% gate using live speed and nose alignment, preserving the sampled motion at each transition.</summary>
    private ManualFlightState AdvanceManualCruisePhase(ManualFlightState flight, ShipKinematicState state,
        EffectiveShipManeuverCapability capability)
    {
        if (flight.CruiseState is not (ManualCruiseState.Armed or ManualCruiseState.Dropout)) return flight;

        ulong equilibrium = RadialFlightCapability.From(capability).OrdinaryEquilibrium;
        if (flight.CruiseState == ManualCruiseState.Armed)
            return RadialCruisePolicy.MayEngage(state, equilibrium)
                ? flight with { CruiseState = ManualCruiseState.Cruising, CruiseStartedAt = CurrentTime }
                : flight;

        return ManeuverVector.SpeedMagnitude(state.Velocity) <= RadialCruisePolicy.EntrySpeed(equilibrium)
            ? ResumeOrdinaryFlight(flight, state)
            : flight;
    }

    /// <summary>Restarts throttle timing at the actual end of cruise and reapplies the momentary brake latch if needed.</summary>
    private ManualFlightState ResumeOrdinaryFlight(ManualFlightState flight, ShipKinematicState state) => flight with
    {
        CruiseState = ManualCruiseState.Off,
        CruiseStartedAt = null,
        AdjustedAt = CurrentTime,
        MomentaryBrake = flight.Mode == ManualFlightMode.Momentary && flight.Input.HasFlag(ManualFlightInput.ReverseOrBrake)
            && ManualFlightMotion.ForwardVelocity(state) > 0,
    };

    /// <summary>Only steering is available until cruise ends. The drive or drag supplies all longitudinal acceleration.</summary>
    private static AnalyticManeuverSegment PlanManualCruiseInterval(SimulationTime at, ManualFlightState flight, ShipKinematicState state,
        EffectiveShipManeuverCapability capability, AnalyticManeuverSegment? previous)
    {
        ManualFlightInput steering = flight.Input & SteeringInputs;
        if (flight.CruiseState == ManualCruiseState.Armed)
            return ManualFlightMotion.PlanInterval(at, state, capability, steering | ManualFlightInput.Forward, null, false, previous);

        var radial = RadialFlightCapability.From(capability);
        SimulationDuration duration = ManualFlightMotion.SampleDuration;
        PreciseManeuverRemainder remainder = previous?.EvaluatePrecise(at).Remainder ?? PreciseManeuverRemainder.Zero;
        int turn = (steering.HasFlag(ManualFlightInput.TurnRight) ? 1 : 0) - (steering.HasFlag(ManualFlightInput.TurnLeft) ? 1 : 0);
        var ordinaryTurn = new ShipAngularRate(checked(turn * (long)capability.TurnRate.MillidegreesPerSecond));
        return flight.CruiseState == ManualCruiseState.Cruising
            ? RadialCruisePolicy.PlanCruiseInterval(at, duration, state, remainder, radial.Drag, radial.Forward,
                new SimulationDuration(at.Milliseconds - flight.CruiseStartedAt!.Value.Milliseconds), ordinaryTurn, radial.OrdinaryEquilibrium)
            : RadialCruisePolicy.PlanDropoutInterval(at, duration, state, remainder, radial.Drag, ordinaryTurn, radial.OrdinaryEquilibrium);
    }

    /// <summary>Preserves the midpoint and fractional end of a saved cruise sample only if it matches neutral input.</summary>
    private static bool CanRetainManualCruiseSample(ManualFlightState flight, AnalyticManeuverSegment interval,
        EffectiveShipManeuverCapability capability)
    {
        if (flight.CruiseState == ManualCruiseState.Off || interval.AngularRate != ShipAngularRate.Zero
            || flight.CruiseStartedAt > interval.StartsAt
            || interval.EndsAt.Milliseconds - interval.StartsAt.Milliseconds != ManualFlightMotion.SampleDuration.Milliseconds)
            return false;

        AnalyticManeuverSegment expected = PlanManualCruiseInterval(interval.StartsAt, flight, interval.Start, capability, interval);
        return interval == expected && ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(expected) is null;
    }

    /// <summary>Uses the simulation clock so that pausing or saving cannot advance the cruise ramp.</summary>
    private SimulationDuration? ManualCruiseElapsed(ManualFlightState flight) => flight.CruiseStartedAt is { } started
        ? new SimulationDuration(CurrentTime.Milliseconds - started.Milliseconds)
        : null;

    /// <summary>Rejects missing or future ramp origins and stop requests that conflict with an active drive.</summary>
    private bool IsValidManualCruiseCheckpoint(ManualFlightCheckpoint flight) => flight.Cruise switch
    {
        null or { State: ManualCruiseState.Off, StartedAt: null } => true,
        { State: ManualCruiseState.Armed, StartedAt: null } => !flight.FullStop,
        { State: ManualCruiseState.Cruising, StartedAt: { } started } => !flight.FullStop && started <= CurrentTime,
        { State: ManualCruiseState.Dropout, StartedAt: null } => true,
        _ => false,
    };
}
