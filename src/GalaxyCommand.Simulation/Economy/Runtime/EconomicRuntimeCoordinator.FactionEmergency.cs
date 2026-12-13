using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

public sealed partial class EconomicRuntimeCoordinator
{
    /// <summary>Approves a lower-priority release only when an essential delivery needs the earlier capacity.</summary>
    private bool ConsiderEmergencyFreightRelease(FactionPlanningDomain planning, PlanningRequest urgent,
        TransportTiming timing, SimulationTime now)
    {
        if (!planning.IsCurrent(urgent.Version) || urgent.Terms is not FreightPlanningTerms terms
            || terms.LatestDelivery is not { } cutoff
            || !urgent.Outcomes.Any(outcome => outcome.Tier == CouncilOutcomeTier.EssentialOperation))
            return false;

        foreach (PlanningTransportAdmission admission in planning.TransportAdmissions())
        {
            if (admission.Forecast is not { } forecast
                || planning.Find(admission.Version) is not { } lower || lower.Faction != urgent.Faction
                || lower.Outcomes.Any(outcome => outcome.Tier == CouncilOutcomeTier.EssentialOperation)
                || _transportBoard.GetJob(admission.Job) is not { } job
                || _ships.GetFreighter(job.ShipId) is not { } ship || ship.ActiveJobId != job.Id
                || planning.FindEmergencyRelease(job.Id) is not null
                || !TryGetEarlyReleasePoint(job, ship, now, out SimulationTime early, out LocationId location))
                continue;

            var immediate = new Freighter(ship.ShipId, location, ship.CargoInventoryId);
            var preserved = new Freighter(ship.ShipId, job.DestinationLocationId, ship.CargoInventoryId);
            var work = new FactionFreightRequest(terms.DestinationInventory, terms.Destination, terms.Material,
                terms.Quantity, cutoff, terms.SourceInventory);
            if (forecast.DeliveredAt <= early || early > cutoff
                || !AssessReleaseOption(immediate, work, timing, early)
                || forecast.DeliveredAt <= cutoff && AssessReleaseOption(preserved, work, timing, forecast.DeliveredAt))
                continue;

            var late = new CouncilOption("keep-current-work", [.. lower.Outcomes]);
            var release = new CouncilOption("release-for-essential-work", [.. urgent.Outcomes]);
            CouncilDecision decision = CouncilPolicy.Decide(planning.GovernmentFor(urgent.Faction), [late, release]);
            if (decision.Selected != release) continue;

            planning.RecordEmergencyRelease(new(urgent.Version, job.Id, now));
            return TryApplyPlanningRelease(job, now);
        }
        return false;
    }

    /// <summary>Quotes released capacity through the same owner estimator used by ordinary requests.</summary>
    private bool AssessReleaseOption(Freighter ship, FactionFreightRequest work, TransportTiming timing,
        SimulationTime at) => CaptureFactionDirectionAuthority?.Invoke(ship.ShipId) is { } authority
        && Planning!.Directions.CaptureForShip(authority, at).Select(selection => selection.Direction.Terms)
            .OfType<PlanningConstraintDirection>().All(constraint => ConstraintAllowsFreight(constraint, work.DestinationLocationId))
        && LogisticsSystem.AssessFactionFreight(_transportBoard, [ship], _inventories,
            _navigation, timing, work, at, CheckFactionEndpointAccess).Options.Count > 0;

    /// <summary>Tries releases that can finish without a new movement event, such as an already idle transfer.</summary>
    private void ApplyPendingDirectionReleases(FactionPlanningDomain planning, SimulationTime now)
    {
        foreach (PlanningDirectionWorkReference.Transport reference in planning.Directions.CaptureReleaseRequests()
                     .Select(admission => admission.Reference).OfType<PlanningDirectionWorkReference.Transport>())
        {
            if (_transportBoard.GetJob(reference.Id) is { } job)
                _ = TryApplyPlanningRelease(job, now);
        }
    }

    /// <summary>Previews a boundary only while cargo is still at the source and interruption can release a useful ship.</summary>
    private static bool TryGetEarlyReleasePoint(TransportJob job, Freighter ship, SimulationTime now,
        out SimulationTime early, out LocationId location)
    {
        early = now;
        location = ship.LocationId;
        if (job.Status is TransportJobStatus.Assigned or TransportJobStatus.WaitingForRouteToSource)
            return true;
        if (job.Status == TransportJobStatus.TravelingToSource && job.TransitionAt is { } arrival)
        {
            early = arrival;
            location = job.SourceLocationId;
            return true;
        }
        return false;
    }

    /// <summary>Applies council-approved or direction-expiry release at an owner-confirmed boundary.</summary>
    private bool TryApplyPlanningRelease(TransportJob job, SimulationTime now, TransportEventCoreCommit? boundary = null)
    {
        if (Planning is not { } planning || planning.FindDelegation(job.ShipId) is not { } delegation)
            return false;

        PlanningEmergencyRelease? emergency = planning.FindEmergencyRelease(job.Id);
        bool approvedEmergency = emergency is not null && planning.IsCurrent(emergency.Need)
            && emergency.LastRejectedGeneration != job.Generation;
        bool requestedDirectionRelease = planning.Directions.CaptureReleaseRequests().Any(admission =>
            admission.Reference is PlanningDirectionWorkReference.Transport reference && reference.Id == job.Id);
        if (!approvedEmergency && !requestedDirectionRelease)
            return false;

        FactionFreightReleaseReceipt receipt = _transportBoard.TryReleaseFactionFreight(job.Id, job.Generation,
            _ships, _inventories, now, _ => CanControlFactionFreighter?.Invoke(delegation) == true, boundary);
        if (receipt.Status == FactionFreightReleaseStatus.Rejected && emergency is not null)
            planning.RecordEmergencyRelease(emergency with { LastRejectedGeneration = job.Generation });
        return receipt.Status == FactionFreightReleaseStatus.Released;
    }
}
