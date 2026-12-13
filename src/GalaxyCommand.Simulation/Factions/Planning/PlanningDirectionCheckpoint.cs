namespace GalaxyCommand.Simulation.Factions.Planning;

internal sealed record PlanningDirectionCheckpoint(
    ulong LastId,
    IReadOnlyList<PlanningDirection> Directions,
    IReadOnlyList<PlanningDirectionAdmission> Admissions);

internal sealed partial class PlanningDirectionTracker
{
    /// <summary>Captures direction and its owner references without executing pending releases.</summary>
    internal PlanningDirectionCheckpoint? CaptureCheckpoint() => _lastId == 0 ? null
        : new(_lastId, Capture(), Array.AsReadOnly(_admissions.Values.ToArray()));

    /// <summary>Restores exact revisions and releases without issuing direction or replaying a work admission.</summary>
    internal static CheckpointResult<PlanningDirectionTracker> RestoreCheckpoint(PlanningDirectionCheckpoint? checkpoint)
    {
        var tracker = new PlanningDirectionTracker();
        if (checkpoint is null)
        {
            return CheckpointResult<PlanningDirectionTracker>.Success(tracker);
        }

        try
        {
            tracker.RestoreDirections(checkpoint);
            tracker.RestoreAdmissions(checkpoint);
            return CheckpointResult<PlanningDirectionTracker>.Success(tracker);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException)
        {
            return CheckpointResult<PlanningDirectionTracker>.Rejected(
                new CheckpointValidationFailure("$.checkpoint.economy.planning.direction", error.Message));
        }
    }

    /// <summary>Validates retained scope, time bounds, and the exact ID highwater before restoring direction.</summary>
    private void RestoreDirections(PlanningDirectionCheckpoint checkpoint)
    {
        if (checkpoint.Directions is null)
        {
            throw new ArgumentException("Direction checkpoint must include retained direction.");
        }

        foreach (PlanningDirection saved in checkpoint.Directions)
        {
            if (saved is null)
            {
                throw new ArgumentException("Direction checkpoint contains missing direction.");
            }

            ValidateDirection(saved);
            if (saved.Version.Id.Value != checked(_lastId + 1) || saved.Withdrawn && saved.Version.Revision == 1)
            {
                throw new ArgumentException("Direction identities must be retained in commit order.");
            }

            PlanningDirection restored = saved with
            {
                Terms = FreezeTerms(saved.Terms),
                Scope = Array.AsReadOnly(saved.Scope.ToArray()),
            };
            CheckCompetingAssignments(restored);
            _directions.Add(saved.Version.Id.Value, restored);
            _lastId = saved.Version.Id.Value;
        }

        if (_lastId != checkpoint.LastId)
        {
            throw new ArgumentException("Direction allocator does not match retained identities.");
        }
    }

    /// <summary>Validates the exact order reference and retained assignment identity for every admitted commitment.</summary>
    private void RestoreAdmissions(PlanningDirectionCheckpoint checkpoint)
    {
        if (checkpoint.Admissions is null)
        {
            throw new ArgumentException("Direction checkpoint must include admission references.");
        }

        var references = new HashSet<PlanningDirectionWorkReference>();
        ulong previous = 0;
        foreach (PlanningDirectionAdmission admission in checkpoint.Admissions)
        {
            if (admission is null || admission.Version.Id.Value <= previous || admission.Version.Revision == 0
                || !_directions.TryGetValue(admission.Version.Id.Value, out PlanningDirection? direction)
                || direction.Terms is not PlanningAssignmentDirection || admission.Ship != direction.Scope[0].Ship
                || admission.Version.Revision > direction.Version.Revision || direction.Withdrawn && !admission.ReleaseRequested
                || !IsValidReference(admission.Reference) || !references.Add(admission.Reference)
                || !_admittedShips.Add(admission.Ship))
            {
                throw new ArgumentException("Direction admission references must identify distinct admitted assignments.");
            }

            _admissions.Add(admission.Version.Id.Value, admission);
            previous = admission.Version.Id.Value;
        }
    }
}
