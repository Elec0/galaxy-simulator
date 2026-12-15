namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    /// <summary>Captures only the first physical leg of an activating move. A connector emergence owns its later decisions.</summary>
    private LocalRouteRequest? CaptureInitialMoveRoute(MoveOrderProposal proposal)
    {
        if (IsManualFlightShip(proposal.ShipId) || proposal.Plan is null)
            return null;

        SimulationTime at = CurrentTime;
        ShipKinematicState start = _movement.KinematicStateAt(proposal.ShipId, at)
            ?? throw new InvalidOperationException($"Ship {proposal.ShipId} has no local state for its replacement move.");
        ShipSpatialState? spatial = _movement.GetState(proposal.ShipId);
        var active = spatial as ShipSpatialState.AnalyticManeuver;
        PreciseManeuverRemainder remainder = active?.Maneuver.Plan.RadialSampleAt(at)?.EvaluatePrecise(at).Remainder ?? default;
        bool dropCruise = proposal.Placement == OrderPlacement.ReplaceAll
            && active?.Maneuver.CurrentPhase?.Kind is ManeuverPhaseKind.CruiseTravel or ManeuverPhaseKind.CruiseDropoutBrake;
        TravelLeg[] remaining = proposal.Plan.Legs.SkipWhile(static leg => leg is TravelLeg.Local local
            && (local.Duration == SimulationDuration.Zero || local.Origin == local.Destination)).ToArray();
        if (remaining.FirstOrDefault() is TravelLeg.Local first)
            return CaptureLocalLegRoute(at, start, remainder, remaining, first, proposal.RequestedHeading,
                ResolveManeuverCapability(proposal.ShipId), dropCruise);

        if (remaining.Length != 0 || RuntimeDestinationSatisfied(proposal.ShipId, start.Position, proposal.Destination, proposal.RequestedHeading)
            || !DestinationSatisfied(start.Position, proposal.Destination))
            return null;

        return new LocalRouteRequest(at, start, remainder, [start.Position], proposal.RequestedHeading,
            ResolveManeuverCapability(proposal.ShipId), dropCruise);
    }

    /// <summary>Holds ordered preflight results and uncommitted physical routes for a single group command.</summary>
    internal sealed class GroupMoveWork(ActorOrderRuntimeCoordinator owner, CommandSource source, MoveShipGroupCommand command,
        RoutePlanningExecution? execution) : IDisposable
    {
        private SystemPosition[]? _destinations;
        private readonly List<MoveOrderProposal> _proposals = new(command.ShipIds.Count);
        private readonly List<PreparedLocalRoute?> _routes = new(command.ShipIds.Count);
        private readonly List<LocalRouteRequest?>? _requests = execution is null ? null : new(command.ShipIds.Count);
        private RoutePlanningBatch<PreparedLocalRoute?>? _evaluation;
        private CommandResult? _rejection;

        internal IReadOnlyList<PreparedLocalRoute?> Routes => _routes;
        internal GroupMoveOrderEvaluation Evaluation => new(_proposals, _rejection);
        internal int PreparedShips => _routes.Count;
        internal bool IsReady => _rejection is not null || PreparedShips == command.ShipIds.Count;

        /// <summary>Bounds owner work and polls the worker task without blocking the simulation owner.</summary>
        internal bool Advance(int maximumShips)
        {
            if (IsReady) return true;
            if (_evaluation is { } pending)
            {
                if (!pending.TryRead(out PreparedLocalRoute?[]? routes)) return false;
                _routes.AddRange(routes);
                pending.Dispose();
                _evaluation = null;
                return true;
            }

            if (_destinations is null)
            {
                IReadOnlyList<SystemPosition> destinations = owner._groupMoveFormationResolver.Resolve(command.ShipIds, command.Destination);
                if (destinations.Count != command.ShipIds.Count)
                {
                    _rejection = InvalidGroupFormation();
                    return true;
                }
                _destinations = destinations.ToArray();
            }

            for (int index = 0; index < maximumShips && !IsReady; index++)
            {
                if (_proposals.Count < command.ShipIds.Count)
                {
                    int memberIndex = _proposals.Count;
                    MoveOrderEvaluation member = owner.EvaluateGroupMoveMember(source, command.ShipIds[memberIndex], _destinations[memberIndex]);
                    if (member.Rejection is { } rejected)
                        _rejection = rejected;
                    else
                        _proposals.Add(member.Proposal!);
                    continue;
                }

                int routeIndex = _requests?.Count ?? PreparedShips;
                LocalRouteRequest? request = owner.CaptureInitialMoveRoute(_proposals[routeIndex]);
                if (_requests is null)
                {
                    _routes.Add(request?.Solve());
                    continue;
                }

                _requests.Add(request);
                if (_requests.Count < command.ShipIds.Count) continue;

                // Transfer only copied inputs. The static solver cannot capture this work or the session owner.
                _evaluation = execution!.Start(_requests.ToArray(), static input => input?.Solve());
                return false;
            }

            return IsReady;
        }

        /// <summary>Stops unstarted solves and observes failures even if the owner will never poll again.</summary>
        public void Dispose() => _evaluation?.Dispose();
    }

    private static CommandResult InvalidGroupFormation() => CommandResult.Rejected(CommandRejectionCodes.InvalidIntent,
        "The group formation resolver did not return one destination per ship.");

    internal void PoisonMoveCommit() => _isPoisoned = true;
}
