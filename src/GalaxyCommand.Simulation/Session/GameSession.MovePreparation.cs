namespace GalaxyCommand.Simulation;

public sealed partial class GameSession
{
    private MovePreparation? _pendingMove;

    /// <summary>
    /// Holds the completed timestamp while preparing a FIFO prefix of independent moves. Repeated ships and
    /// dynamic destinations need separate prefixes. The owner must commit or dispose the work before mutating the session.
    /// </summary>
    public MovePreparation BeginMovePreparation(IReadOnlyList<(CommandSource Source, MoveShipCommand Command)> moves,
        RoutePlanningExecution execution)
    {
        EnsureCanMutate();
        ArgumentNullException.ThrowIfNull(moves);
        ArgumentNullException.ThrowIfNull(execution);
        if (!_runtime.IsAtCompletedBoundary)
            throw new InvalidOperationException("Move preparation requires a completed simulation timestamp.");

        (CommandSource Source, MoveShipCommand Command)[] captured = moves.ToArray();
        ArgumentOutOfRangeException.ThrowIfZero(captured.Length, nameof(moves));
        var ships = new HashSet<ShipId>();
        foreach ((CommandSource source, MoveShipCommand command) in captured)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(command);
            if (!ships.Add(command.ShipId) || (captured.Length > 1 && command.Destination is not NavigationDestination.Position))
                throw new ArgumentException("Multiple moves must use fixed positions and distinct ships.", nameof(moves));
        }

        var work = new ActorOrderRuntimeCoordinator.MoveWork(_runtime, captured, execution);
        return _pendingMove = new MovePreparation(this, captured, work);
    }

    /// <summary>Verifies that the preparation still owns the held boundary.</summary>
    internal void RequireMovePreparation(MovePreparation preparation)
    {
        EnsureHealthy();
        if (!ReferenceEquals(_pendingMove, preparation))
            throw new InvalidOperationException("The move preparation no longer owns the session boundary.");
    }

    /// <summary>Preserves one command sequence and disclosure boundary per move in original capture order.</summary>
    internal IReadOnlyList<GameplayCommandRecord> CommitPreparedMoves(MovePreparation preparation,
        (CommandSource Source, MoveShipCommand Command)[] moves, ActorOrderRuntimeCoordinator.MoveWork work)
    {
        RequireMovePreparation(preparation);
        _pendingMove = null;
        try
        {
            var results = new GameplayCommandRecord[moves.Length];
            for (int index = 0; index < results.Length; index++)
            {
                (CommandSource source, MoveShipCommand command) = moves[index];
                ActorOrderRuntimeCoordinator.PreparedMove prepared = work.At(index);
                results[index] = _commands.SubmitPrepared(CurrentTime, source, command,
                    envelope => _runtime.Handle(envelope, preparedMove: prepared));
                CompletePlayerDisclosureIfIdle();
            }

            return Array.AsReadOnly(results);
        }
        catch
        {
            _runtime.PoisonMoveCommit();
            throw;
        }
    }

    /// <summary>Releases an abandoned boundary without emitting command records or facts.</summary>
    internal void AbandonMovePreparation(MovePreparation preparation)
    {
        if (ReferenceEquals(_pendingMove, preparation)) _pendingMove = null;
    }
}

/// <summary>Owner-thread handle for preparing independent move commands while the world holds its timestamp.</summary>
public sealed class MovePreparation : IDisposable
{
    private readonly GameSession _session;
    private readonly (CommandSource Source, MoveShipCommand Command)[] _moves;
    private ActorOrderRuntimeCoordinator.MoveWork? _work;

    internal MovePreparation(GameSession session, (CommandSource Source, MoveShipCommand Command)[] moves,
        ActorOrderRuntimeCoordinator.MoveWork work)
    {
        _session = session;
        _moves = moves;
        _work = work;
    }

    /// <summary>Captures at most the given number of moves or polls for worker results without blocking.</summary>
    public bool Advance(int maximumMoves)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumMoves);
        _session.RequireMovePreparation(this);
        try { return _work!.Advance(maximumMoves); }
        catch { Dispose(); throw; }
    }

    /// <summary>Admits each ready move separately at the held timestamp, in capture order.</summary>
    public IReadOnlyList<GameplayCommandRecord> Commit()
    {
        _session.RequireMovePreparation(this);
        if (!_work!.IsReady)
            throw new InvalidOperationException("Finish preparing the moves before committing them.");

        using ActorOrderRuntimeCoordinator.MoveWork work = _work;
        _work = null;
        return _session.CommitPreparedMoves(this, _moves, work);
    }

    /// <summary>Discards worker results and releases the held boundary without admitting any moves.</summary>
    public void Dispose()
    {
        _session.AbandonMovePreparation(this);
        _work?.Dispose();
        _work = null;
    }
}
