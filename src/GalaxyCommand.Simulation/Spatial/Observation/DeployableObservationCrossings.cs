using System.Numerics;

namespace GalaxyCommand.Simulation;

/// <summary>Pure crossing evaluation for moving owned sensors against real stationary observation positions.</summary>
internal static class DeployableObservationCrossings
{
    /// <summary>
    /// Finds the next integral boundary that can change persistent coverage.
    /// System/X-sorted target positions prune each swept source extent. Only
    /// known current motion phases are searched; original motion boundaries
    /// still materialize first. Batches return private minima for stable reduction.
    /// </summary>
    internal static SimulationTime? Next(InteractionSpatialReadView view, ShipSensorCoverageInput[] sources,
        IEnumerable<SystemPosition> positions, SimulationTime through, InteractionBatchExecution? execution)
    {
        if (through <= view.Timestamp || sources.Length == 0) return null;
        var targets = positions.Distinct().GroupBy(position => position.SystemId).ToDictionary(group => group.Key,
            group => group.OrderBy(position => position.Position.X.Units).ThenBy(position => position.Position.Y.Units).ToArray());
        if (targets.Count == 0) return null;
        ShipSensorCoverageInput[][] batches = sources.OrderBy(source => source.EntityId.Value).Chunk(128).ToArray();
        SimulationTime? Evaluate(int batch)
        {
            SimulationTime? earliest = null;
            foreach (ShipSensorCoverageInput source in batches[batch])
            {
                InteractionSpatialParticipant? participant = view.Get(source.ShipId);
                if (participant is null || participant.Spatial.Position is not { } position
                    || !targets.TryGetValue(position.SystemId, out SystemPosition[]? candidates)) continue;
                SimulationTime searchEnd = earliest ?? through;
                if (participant.Spatial.Maneuver?.CurrentPhase is { } phase && phase.EndsAt < searchEnd)
                    searchEnd = phase.EndsAt;
                foreach (InteractionPhaseCurve curve in Curves(participant, view.Timestamp, searchEnd))
                {
                    if (earliest is { } first && curve.StartsAt >= first) break;
                    if (FindOnCurve(curve, candidates, source.RadiusUnits, view.Timestamp, searchEnd) is { } next
                        && (earliest is null || next < earliest)) earliest = next;
                }
            }
            return earliest;
        }
        SimulationTime?[] results = execution is null ? Enumerable.Range(0, batches.Length).Select(Evaluate).ToArray()
            : execution.Evaluate(batches.Length, Evaluate);
        return results.Where(result => result is not null).Min();
    }

    /// <summary>Searches the exact interval and prunes targets by the swept extent before root isolation.</summary>
    private static SimulationTime? FindOnCurve(InteractionPhaseCurve curve, SystemPosition[] candidates,
        ulong radius, SimulationTime now, SimulationTime through)
    {
        SimulationTime from = curve.StartsAt > now ? curve.StartsAt : now;
        SimulationTime end = curve.EndsAt < through ? curve.EndsAt : through;
        if (end <= from || InteractionSweptBoundsQuery.Find(curve, from, end) is not { } bounds) return null;

        BigInteger minX = bounds.MinX - radius;
        BigInteger maxX = bounds.MaxX + radius;
        int low = 0, high = candidates.Length;
        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            if (candidates[middle].Position.X.Units < minX) low = middle + 1;
            else high = middle;
        }

        SimulationTime? earliest = null;
        var start = new SimulationTime(checked(from.Milliseconds + 1));
        PreparedInteractionPoint point = PreparedInteractionPoint.Capture(curve, from);
        for (int index = low; index < candidates.Length && candidates[index].Position.X.Units <= maxX; index++)
        {
            SystemPosition target = candidates[index];
            if (target.Position.Y.Units < bounds.MinY - radius || target.Position.Y.Units > bounds.MaxY + radius) continue;
            InteractionPhaseCurve fixedTarget = InteractionPhaseCurve.Fixed(target, from, end);
            bool inside = point.InRange(PreparedInteractionPoint.Capture(fixedTarget, from), radius);
            SweptRangeContact? contact = InteractionPhaseRangeQuery.Find(curve, fixedTarget, start, end, radius, outside: inside);
            if (contact is null) continue;

            // Retain the last integral sample before a fractional crossing, unless it is already observed.
            SimulationTime boundary = contact.Timestamp.Milliseconds > now.Milliseconds + 1
                ? new SimulationTime(contact.Timestamp.Milliseconds - 1) : contact.Timestamp;
            if (earliest is null || boundary < earliest) earliest = boundary;
        }

        return earliest;
    }

    /// <summary>Enumerates the geometry known before the next scheduled opportunity to change direction.</summary>
    private static IEnumerable<InteractionPhaseCurve> Curves(InteractionSpatialParticipant participant,
        SimulationTime now, SimulationTime through)
    {
        if (participant.ManeuverPlan is { } plan)
            return plan.CurrentPhaseCurves(now, through);

        return (participant.Spatial.State is ShipSpatialSnapshotState.InteractionControlled || participant.Spatial.Motion is not null)
            && InteractionProximityQuery.Instant(participant, now) is { } curve ? [curve] : [];
    }
}
