namespace GalaxyCommand.Simulation;

public sealed partial class TransportBoard
{
    /// <summary>Preflights every market and job identity consumed by the ordered freight group.</summary>
    internal bool CanAllocateFactionFreightGroup(TransportIdSequences ids, int count)
    {
        if (!ids.CanAllocateFactionAssignments((ulong)count)
            || !ids.TryPeekFactionAssignment(out DemandRequestId firstDemand, out TransportJobId firstJob))
        {
            return false;
        }

        for (ulong offset = 0; offset < (ulong)count; offset++)
        {
            if (_demands.ContainsKey(new(firstDemand.Value + offset)) || _jobs.ContainsKey(new(firstJob.Value + offset)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Checks the identifiers and inventory capability needed by the selected transport job.</summary>
    internal bool CanCommitFactionFreight(FactionFreightOption selected, TransportIdSequences ids,
        IdSequence<ReservationId> reservationIds, InventoryRegistry inventories) =>
        ids.TryPeekFactionAssignment(out DemandRequestId demandId, out TransportJobId jobId)
        && !_demands.ContainsKey(demandId) && !_jobs.ContainsKey(jobId)
        && reservationIds.TryPeek(out ReservationId reservationId)
        && inventories.Get(selected.SourceInventoryId) is { CanAdmitOutgoingCommitment: true } source
        && source.GetReservation(reservationId) is null && source.GetPhysicalReservation(reservationId) is null;

    /// <summary>
    /// Publishes just the demand represented by the admitted job. Call after preflight in the same
    /// owner commit. Faction planning owns any retry after that job fails or is cancelled.
    /// </summary>
    internal TransportJobId CommitFactionFreight(FactionFreightOption selected, TransportIdSequences ids,
        IdSequence<ReservationId> reservationIds, Freighter freighter, InventoryRegistry inventories, SimulationTime now)
    {
        FactionFreightRequest request = selected.Request;
        var demand = new DemandRequest(ids.AllocateDemand(), request.DestinationInventoryId,
            request.DestinationLocationId, request.MaterialId, request.Quantity, default, now, factionControlled: true);
        TransportJobId job = CommitAssignment(_supplies[selected.OfferId], demand, request.Quantity,
            ids, reservationIds, freighter, inventories, now);
        _demands.Add(demand.Id, demand);
        return job;
    }
}
