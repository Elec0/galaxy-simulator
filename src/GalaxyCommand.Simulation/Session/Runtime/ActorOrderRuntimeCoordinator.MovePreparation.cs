namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    internal sealed record PreparedMove(MoveOrderEvaluation Evaluation, PreparedLocalRoute? InitialRoute, PreparedLinkedRoute? Extension);

    private readonly record struct MoveRouteRequest(LocalRouteRequest? Initial, LinkedRouteRequest? Extension)
    {
        internal SolvedMoveRoutes Solve()
        {
            PreparedLinkedRoute? linked = Extension?.Solve();
            return new SolvedMoveRoutes(Initial?.Solve(), linked, Extension is not null && linked is null);
        }
    }

    private readonly record struct SolvedMoveRoutes(PreparedLocalRoute? Initial, PreparedLinkedRoute? Extension, bool UnreachableExtension);

    /// <summary>Captures either a new local route or an extension of the last committed route for this ship.</summary>
    private MoveRouteRequest CaptureMoveRoutes(MoveOrderProposal? proposal)
    {
        if (proposal is null || IsManualFlightShip(proposal.ShipId)) return default;
        if (proposal.Placement == OrderPlacement.ReplaceAll || _orders.GetActive(proposal.ShipId) is null)
            return new MoveRouteRequest(CaptureInitialMoveRoute(proposal), null);
        return proposal.FlyThroughPrevious ? new MoveRouteRequest(null, CaptureLinkedAppend(proposal)) : default;
    }

    private static CommandResult UnreachableLinkedMove() => CommandResult.Rejected(CommandRejectionCodes.InvalidState,
        "The ship cannot fly through the queued positions from its current course.");

    /// <summary>Captures one FIFO prefix and gives workers only copied kinematics and route inputs.</summary>
    internal sealed class MoveWork(ActorOrderRuntimeCoordinator owner, (CommandSource Source, MoveShipCommand Command)[] moves,
        RoutePlanningExecution execution) : IDisposable
    {
        private readonly MoveOrderEvaluation[] _evaluations = new MoveOrderEvaluation[moves.Length];
        private readonly MoveRouteRequest[] _requests = new MoveRouteRequest[moves.Length];
        private RoutePlanningBatch<SolvedMoveRoutes>? _batch;
        private SolvedMoveRoutes[]? _solved;
        private int _captured;

        internal bool IsReady => _solved is not null;

        /// <summary>Captures bounded owner work, then polls rather than waiting for the worker results.</summary>
        internal bool Advance(int maximumMoves)
        {
            if (IsReady) return true;
            if (_batch is { } pending) return pending.TryRead(out _solved);

            int count = Math.Min(maximumMoves, moves.Length - _captured);
            for (int index = 0; index < count; index++)
            {
                (CommandSource source, MoveShipCommand command) = moves[_captured];
                MoveOrderEvaluation evaluation = owner.EvaluateMove(source, command);
                _evaluations[_captured] = evaluation;
                _requests[_captured++] = owner.CaptureMoveRoutes(evaluation.Proposal);
            }

            if (_captured == moves.Length) _batch = execution.Start(_requests, static request => request.Solve());
            return false;
        }

        /// <summary>Joins one route result to its preflight, preserving a failed extension as a rejected command.</summary>
        internal PreparedMove At(int index)
        {
            SolvedMoveRoutes solved = _solved![index];
            MoveOrderEvaluation evaluation = solved.UnreachableExtension
                ? new MoveOrderEvaluation(null, UnreachableLinkedMove()) : _evaluations[index];
            return new PreparedMove(evaluation, solved.Initial, solved.Extension);
        }

        public void Dispose() => _batch?.Dispose();
    }
}
