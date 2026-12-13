namespace GalaxyCommand.Simulation.Factions.Planning;

public sealed partial class PlanningGoalTracker
{
    /// <summary>Persists observations and due continuations so restore does not wake an unchanged goal.</summary>
    internal PlanningGoalCheckpoint CaptureCheckpoint() => new(_lastObjectiveId,
        Array.AsReadOnly(CanonicalKeys(_policies.Keys).Select(key => _policies[key]).ToArray()),
        Array.AsReadOnly(_pendingClosures.ToArray()));

    /// <summary>Restores identities and pending effects without reevaluating, allocating IDs, or generating work.</summary>
    internal static CheckpointResult<PlanningGoalTracker> RestoreCheckpoint(PlanningGoalCheckpoint checkpoint)
    {
        var result = new PlanningGoalTracker { _lastObjectiveId = checkpoint.LastObjectiveId };
        if (checkpoint.Policies is null || checkpoint.PendingClosures is null)
        {
            return InvalidCheckpoint("Policies and pending closures are required.");
        }

        var ids = new HashSet<PlanningObjectiveId>();
        foreach (PlanningGoalPolicyState? state in checkpoint.Policies)
        {
            if (state?.Policy is not { } policy)
            {
                return InvalidCheckpoint("A planning policy is missing.");
            }

            try
            {
                ValidatePolicy(policy);
            }
            catch (ArgumentException failure)
            {
                return InvalidCheckpoint(failure.Message);
            }

            if (state.Evidence is { } evidence && (evidence.Key != policy.Key || !Enum.IsDefined(evidence.Blocker))
                || state.Goal is { } goal && (!ids.Add(goal.Objective) || goal.Objective.Value == 0
                    || goal.Objective.Value > checkpoint.LastObjectiveId || goal.Key != policy.Key
                    || !Enum.IsDefined(goal.Status) || !Enum.IsDefined(goal.Blocker) || state.Evidence is null)
                || state.NotBefore is not null && (!state.Dirty || state.Goal is null || IsClosed(state.Goal.Status)
                    || state.QueuedAt is null || state.QueuedAt > state.NotBefore)
                || state.QueuedAt is not null && !state.Dirty
                || !result._policies.TryAdd(policy.Key, state with { Policy = Freeze(policy) }))
            {
                return InvalidCheckpoint("Goal identities, observations, or continuation state are inconsistent.");
            }
        }

        foreach (PlanningGoalClosure? closure in checkpoint.PendingClosures)
        {
            if (closure is null || !ids.Add(closure.Objective) || closure.Objective.Value == 0
                || closure.Objective.Value > checkpoint.LastObjectiveId || closure.Reason != PlanningGoalStatus.Withdrawn)
            {
                return InvalidCheckpoint("Pending closures must refer to distinct withdrawn objectives.");
            }

            result._pendingClosures.Add(closure);
        }

        return CheckpointResult<PlanningGoalTracker>.Success(result);
    }

    private static CheckpointResult<PlanningGoalTracker> InvalidCheckpoint(string reason) =>
        CheckpointResult<PlanningGoalTracker>.Rejected(new("$.checkpoint.economy.planning.goals", reason));
}
