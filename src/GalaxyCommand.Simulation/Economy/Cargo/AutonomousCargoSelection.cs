namespace GalaxyCommand.Simulation;

internal sealed record AutonomousCargoCandidate(CargoObjectView Cargo, ulong NetValue);

internal sealed record AutonomousCargoSelectionPage(IReadOnlyList<AutonomousCargoCandidate> Candidates, int? NextOffset);

internal static class AutonomousCargoSelection
{
    private const int MaximumScreenedCandidates = 32;
    private const int MaximumFeasibilityChecks = 4;
    private const ulong MillisecondsPerCostPoint = 10_000;

    /// <summary>
    /// Ranks eligible items in one bounded page of the caller's stable, visible cargo view.
    /// A continuation resumes at the first unprocessed item in that same view.
    /// </summary>
    internal static AutonomousCargoSelectionPage EvaluatePage(IReadOnlyList<CargoObjectView> candidates, int offset,
        Quantity availableCapacity, Func<CargoObjectView, SimulationDuration?> estimateApproach,
        CargoDispositionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(estimateApproach);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, candidates.Count);

        var ranked = new List<AutonomousCargoCandidate>(MaximumFeasibilityChecks);
        int index = offset;
        int feasibilityChecks = 0;
        for (; index < candidates.Count && index - offset < MaximumScreenedCandidates; index++)
        {
            CargoObjectView cargo = candidates[index];
            ulong unitsThatFit = Math.Min(cargo.Quantity.Units, availableCapacity.Units / cargo.UnitCapacityCost.Units);
            if (unitsThatFit == 0) continue;
            if (feasibilityChecks == MaximumFeasibilityChecks) break;

            feasibilityChecks++;
            if (estimateApproach(cargo) is not { } approach) continue;

            ulong recoverableCapacity = checked(unitsThatFit * cargo.UnitCapacityCost.Units);
            SimulationDuration collection = CargoDispositionArithmetic.CollectionDuration(cargo.OccupiedStorage,
                policy.MinimumCollectionDuration, policy.MaximumCollectionDuration, policy.CollectionStorageCap);
            // Round the total once and preserve the full range of both duration inputs before dividing.
            UInt128 totalMilliseconds = (UInt128)approach.Milliseconds + collection.Milliseconds;
            ulong cost = (ulong)((totalMilliseconds + MillisecondsPerCostPoint - 1) / MillisecondsPerCostPoint);
            if (recoverableCapacity > cost)
                ranked.Add(new(cargo, recoverableCapacity - cost));
        }

        return new(Array.AsReadOnly(ranked.OrderByDescending(item => item.NetValue)
            .ThenBy(item => item.Cargo.EntityId.Value).ToArray()), index < candidates.Count ? index : null);
    }
}
