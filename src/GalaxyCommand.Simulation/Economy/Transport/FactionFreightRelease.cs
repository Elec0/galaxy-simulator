namespace GalaxyCommand.Simulation;

public enum FactionFreightReleaseStatus
{
    Rejected,
    AwaitingSafeBoundary,
    Released,
}

/// <summary>The current transport result of an authorized request to release freight work.</summary>
public sealed record FactionFreightReleaseReceipt(
    FactionFreightReleaseStatus Status,
    TransportJobId JobId,
    ShipId? ShipId = null,
    SimulationTime? Time = null,
    Quantity ReleasedSource = default,
    Quantity RetainedCargo = default);

public sealed partial class TransportBoard
{
    /// <summary>
    /// Attempts an authorized freight release and reports the actual released quantity. Travel and
    /// transfer steps retain their claims until an owner event reaches a safe continuation boundary.
    /// </summary>
    internal FactionFreightReleaseReceipt TryReleaseFactionFreight(
        TransportJobId jobId,
        EventGeneration expectedGeneration,
        ShipRegistry ships,
        InventoryRegistry inventories,
        SimulationTime now,
        Func<ShipId, bool> canRelease,
        TransportEventCoreCommit? committedBoundary = null)
    {
        if (GetJob(jobId) is not { } job
            || job.Generation != expectedGeneration
            || ships.GetFreighter(job.ShipId) is not { } freighter
            || freighter.ActiveJobId != jobId
            || !canRelease(freighter.ShipId))
        {
            return new(FactionFreightReleaseStatus.Rejected, jobId);
        }

        bool loadingCommitted = job.Status == TransportJobStatus.Loading
            && MatchesCommittedBoundary(job, freighter, now, committedBoundary, TravelTarget.Destination)
            && inventories.Get(job.SourceInventoryId)?.GetReservation(job.SourceReservationId) is null
            && inventories.Get(freighter.CargoInventoryId) is { } cargo
            && cargo.Stored(job.MaterialId) >= job.Quantity;
        bool atBoundary = job.Status switch
        {
            TransportJobStatus.TravelingToSource or TransportJobStatus.TravelingToDestination =>
                IsCommittedArrival(job, freighter, now, committedBoundary),
            TransportJobStatus.Loading => loadingCommitted,
            TransportJobStatus.Unloading => false,
            _ => true,
        };
        if (!atBoundary)
        {
            return new(FactionFreightReleaseStatus.AwaitingSafeBoundary, jobId, job.ShipId, job.TransitionAt);
        }

        if (!TryPrepareCancellationForEntityRemoval(job, freighter, inventories, out var prepared, loadingCommitted))
        {
            return new(FactionFreightReleaseStatus.Rejected, jobId, job.ShipId);
        }

        Quantity releasedSource = prepared!.Supply is null ? Quantity.Zero : job.Quantity;
        Quantity retainedCargo = prepared.Supply is null ? job.Quantity : Quantity.Zero;
        CancelOrInterrupt(jobId, freighter, inventories, loadingCommitted);
        return new(FactionFreightReleaseStatus.Released, jobId, job.ShipId, now, releasedSource, retainedCargo);
    }

    /// <summary>Recognizes a completed arrival before the owner schedules the next transport step.</summary>
    private static bool IsCommittedArrival(TransportJob job, Freighter freighter, SimulationTime now,
        TransportEventCoreCommit? boundary)
    {
        bool toSource = job.Status == TransportJobStatus.TravelingToSource;
        return freighter.LocationId == (toSource ? job.SourceLocationId : job.DestinationLocationId)
            && MatchesCommittedBoundary(job, freighter, now, boundary, toSource ? TravelTarget.Source : TravelTarget.Destination);
    }

    private static bool MatchesCommittedBoundary(TransportJob job, Freighter freighter, SimulationTime now,
        TransportEventCoreCommit? boundary, TravelTarget target) =>
        boundary is { Disposition: ScheduledEventDisposition.Applied }
        && boundary.JobId == job.Id && boundary.ShipId == freighter.ShipId
        && boundary.ContinuationTarget == target && job.TransitionAt == now;
}
