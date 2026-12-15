namespace GalaxyCommand.Simulation;

public sealed partial class GameSession
{
    private GroupMovePreparation? _pendingGroupMove;

    /// <summary>
    /// Holds the current completed simulation timestamp while the owner incrementally prepares an atomic group move.
    /// With execution options, route solving uses background workers after the owner captures the inputs.
    /// Read-only views remain available. Commit or dispose the preparation before starting other session mutations.
    /// </summary>
    public GroupMovePreparation BeginGroupMovePreparation(CommandSource source, MoveShipGroupCommand command,
        RoutePlanningExecution? execution = null)
    {
        EnsureCanMutate();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(command);
        if (!_runtime.IsAtCompletedBoundary)
            throw new InvalidOperationException("Group move preparation requires a completed simulation timestamp.");

        var work = new ActorOrderRuntimeCoordinator.GroupMoveWork(_runtime, source, command, execution);
        return _pendingGroupMove = new GroupMovePreparation(this, source, command, work);
    }

    /// <summary>Checks ownership of the captured state before a preparation uses it.</summary>
    internal void RequireGroupPreparation(GroupMovePreparation preparation)
    {
        EnsureHealthy();
        if (!ReferenceEquals(_pendingGroupMove, preparation))
            throw new InvalidOperationException("The group move preparation no longer owns the session boundary.");
    }

    /// <summary>Admits one command and commits the previously selected routes under its ordinary causal envelope.</summary>
    internal GameplayCommandRecord CommitPreparedGroupMove(GroupMovePreparation preparation, CommandSource source,
        MoveShipGroupCommand command, ActorOrderRuntimeCoordinator.GroupMoveWork work)
    {
        RequireGroupPreparation(preparation);
        if (!work.IsReady)
            throw new InvalidOperationException("Finish preparing the group move before committing it.");

        _pendingGroupMove = null;
        try
        {
            GameplayCommandRecord result = _commands.SubmitPrepared(CurrentTime, source, command,
                envelope => _runtime.Handle(envelope, work));
            CompletePlayerDisclosureIfIdle();
            return result;
        }
        catch
        {
            // An invariant failure can occur after a member has committed, so never expose the remaining partial state.
            _runtime.PoisonMoveCommit();
            throw;
        }
    }

    /// <summary>Discards pending preparations without touching command or movement authority.</summary>
    internal void AbandonGroupMove(GroupMovePreparation preparation)
    {
        if (ReferenceEquals(_pendingGroupMove, preparation)) _pendingGroupMove = null;
    }

    /// <summary>Protects the stable read boundary from even same-timestamp mutations during move preparation.</summary>
    private void EnsureCanMutate()
    {
        EnsureHealthy();
        if (_pendingGroupMove is not null)
            throw new InvalidOperationException("Finish the pending group move before mutating the session.");
        if (_pendingMove is not null)
            throw new InvalidOperationException("Finish the pending moves before mutating the session.");
    }
}

/// <summary>Owner-thread handle for preparing one group move without changing the committed view.</summary>
public sealed class GroupMovePreparation : IDisposable
{
    private readonly GameSession _session;
    private readonly CommandSource _source;
    private readonly MoveShipGroupCommand _command;
    private ActorOrderRuntimeCoordinator.GroupMoveWork? _work;

    internal GroupMovePreparation(GameSession session, CommandSource source, MoveShipGroupCommand command,
        ActorOrderRuntimeCoordinator.GroupMoveWork work)
    {
        _session = session;
        _source = source;
        _command = command;
        _work = work;
    }

    public int TotalShips => _command.ShipIds.Count;

    public int PreparedShips => _work?.PreparedShips ?? 0;

    /// <summary>
    /// Processes at most the given number of owner operations and never waits for a background batch.
    /// True means the command can commit. With serial execution, each route solve uses an owner operation.
    /// </summary>
    public bool Advance(int maximumShips)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumShips);
        _session.RequireGroupPreparation(this);
        try { return _work!.Advance(maximumShips); }
        catch { Dispose(); throw; }
    }

    /// <summary>Publishes one ready accepted or rejected command. Every accepted member moves under the same commit.</summary>
    public GameplayCommandRecord Commit()
    {
        _session.RequireGroupPreparation(this);
        if (!_work!.IsReady)
            throw new InvalidOperationException("Finish preparing the group move before committing it.");

        using ActorOrderRuntimeCoordinator.GroupMoveWork work = _work;
        _work = null;
        return _session.CommitPreparedGroupMove(this, _source, _command, work);
    }

    /// <summary>Releases an abandoned hold and its uncommitted routes without admitting a command.</summary>
    public void Dispose()
    {
        _session.AbandonGroupMove(this);
        _work?.Dispose();
        _work = null;
    }
}
