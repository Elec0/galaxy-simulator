namespace GalaxyCommand.Simulation.Factions.Planning;

internal sealed record FactionPlanningCheckpoint(
    IReadOnlyList<PlanningRequest> Requests,
    IReadOnlyList<FactionPlanningDelegation> Delegations,
    IReadOnlyList<PlanningTransportAdmission> TransportAdmissions,
    IReadOnlyList<PlanningProductionAdmission> ProductionAdmissions,
    IReadOnlyList<ScheduledPlanningFreight> ScheduledFreight,
    IReadOnlyList<FactionGovernmentSetup> Governments,
    CouncilDisputeLedgerState Disputes,
    PlanningGoalCheckpoint Goals,
    PlanningDirectionCheckpoint? Direction,
    IReadOnlyList<PlanningEmergencyRelease> EmergencyReleases,
    PlanningAssessmentCheckpoint Assessments,
    IReadOnlyList<PlanningFreightDeliveryCredit> FreightDeliveries);

public sealed partial class FactionPlanningDomain
{
    /// <summary>Captures committed request history and references to work that owners already accepted.</summary>
    internal FactionPlanningCheckpoint? CaptureCheckpoint() => _lastRequestId == 0 && _delegations.Count == 0
        && _governments.Count == 0 && Goals.CapturePolicies().Count == 0 && Directions.Capture().Count == 0
        ? null
        : new(_history.Values.ToArray(), _delegations.Values.OrderBy(value => value.Ship.Value).ToArray(),
            _transportAdmissions.Values.OrderBy(admission => admission.Version.Id.Value).ToArray(),
            _productionAdmissions.Values.OrderBy(admission => admission.Version.Id.Value).ToArray(),
            _scheduledFreight.Values.OrderBy(step => step.Version.Id.Value).ToArray(),
            _governments.OrderBy(government => government.Key.Value)
                .Select(government => new FactionGovernmentSetup(government.Key, government.Value)).ToArray(),
            Disputes.Capture(), Goals.CaptureCheckpoint(), Directions.CaptureCheckpoint(),
            _emergencyReleases.Values.OrderBy(release => release.Job.Value).ToArray(), Assessments.Capture(),
            CaptureFreightDeliveryCredits());

    /// <summary>Restores requests and verifies owner links without adding work or advancing an allocator.</summary>
    internal static CheckpointResult<FactionPlanningDomain> RestoreCheckpoint(
        FactionPlanningCheckpoint? checkpoint, TransportBoard transport,
        IReadOnlyDictionary<FacilityId, ProductionLine> production)
    {
        if (checkpoint is null)
            return CheckpointResult<FactionPlanningDomain>.Success(new());

        try
        {
            CheckpointResult<PlanningGoalTracker> goals = PlanningGoalTracker.RestoreCheckpoint(checkpoint.Goals);
            if (!goals.IsSuccess)
                return CheckpointResult<FactionPlanningDomain>.Rejected(goals.Failure!);
            CheckpointResult<PlanningDirectionTracker> directions = PlanningDirectionTracker.RestoreCheckpoint(checkpoint.Direction);
            if (!directions.IsSuccess)
                return CheckpointResult<FactionPlanningDomain>.Rejected(directions.Failure!);
            if (checkpoint.Direction?.Admissions.Any(admission =>
                    admission.Reference is PlanningDirectionWorkReference.Transport job
                    && transport.GetJob(job.Id)?.ShipId != admission.Ship) == true)
                throw new ArgumentException("A direction's transport admission does not refer to its recipient's job.");
            var planning = new FactionPlanningDomain(checkpoint.Delegations, checkpoint.Governments)
            {
                Disputes = new CouncilDisputes(checkpoint.Disputes),
                Goals = goals.Value!,
                Directions = directions.Value!,
                Assessments = new PlanningAssessmentTracker(checkpoint.Assessments),
            };
            foreach (PlanningRequest request in checkpoint.Requests)
            {
                planning.RestoreRequest(request);
            }
            if (checkpoint.Assessments.Assessments.Any(assessment => planning.Find(assessment.Version) is null))
                throw new ArgumentException("A retained assessment does not refer to known request terms.");
            planning.RestoreFreightDeliveryCredits(checkpoint.FreightDeliveries, transport);

            foreach (PlanningTransportAdmission admission in checkpoint.TransportAdmissions)
            {
                if (planning.Find(admission.Version) is not { } admitted
                    || transport.GetJob(admission.Job) is not { } job
                    || transport.GetDemand(job.DemandRequestId)?.FactionControlled != true
                    || !admitted.Alternatives.Prepend(admitted.Terms).OfType<FreightPlanningTerms>().Any(terms =>
                        job.DestinationInventoryId == terms.DestinationInventory && job.DestinationLocationId == terms.Destination
                        && job.MaterialId == terms.Material && job.Quantity <= terms.Quantity
                        && (terms.SourceInventory is null || terms.SourceInventory == job.SourceInventoryId))
                    || !planning._transportAdmissions.TryAdd(admission.Version.Id, admission))
                    throw new ArgumentException("A retained transport admission does not match its request and owner.");
            }

            foreach (PlanningProductionAdmission admission in checkpoint.ProductionAdmissions)
            {
                if (planning.Find(admission.Version) is not { } admitted
                    || production.GetValueOrDefault(admission.Facility)?.GetJob(admission.Job) is not { } job
                    || !admitted.Alternatives.Prepend(admitted.Terms).OfType<ProductionPlanningTerms>().Any(terms =>
                        terms.Facility == admission.Facility && terms.Output == job.Recipe.OutputMaterial
                        && (terms.MinimumQuantity is null || terms.MinimumQuantity <= job.Recipe.OutputQuantity))
                    || !planning._productionAdmissions.TryAdd(admission.Version.Id, admission))
                    throw new ArgumentException("A retained production admission does not match its request and owner.");
            }

            foreach (ScheduledPlanningFreight step in checkpoint.ScheduledFreight)
            {
                if (!planning.IsCurrent(step.Version)
                    || transport.GetJob(step.AfterJob) is not { } prior || prior.ShipId != step.Option.ShipId
                    || step.Option.DeliveredAt < step.Option.StartsAt
                    || !planning._scheduledFreight.TryAdd(step.Version.Id, step))
                    throw new ArgumentException("A scheduled freight step does not match a current request and predecessor.");
            }

            foreach (PlanningEmergencyRelease release in checkpoint.EmergencyReleases)
            {
                if (planning.Find(release.Need) is null
                    || !planning._transportAdmissions.Values.Any(admission => admission.Job == release.Job)
                    || !planning._emergencyReleases.TryAdd(release.Job, release))
                    throw new ArgumentException("An emergency release does not match its need and transport job.");
            }

            if (planning._current.Values.Any(request => request.Disposition == PlanningRequestDisposition.Admitted
                    && !planning._transportAdmissions.ContainsKey(request.Version.Id)
                    && !planning._productionAdmissions.ContainsKey(request.Version.Id)))
                throw new ArgumentException("An admitted request must reference its owner job.");

            return CheckpointResult<FactionPlanningDomain>.Success(planning);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException)
        {
            return CheckpointResult<FactionPlanningDomain>.Rejected(
                new CheckpointValidationFailure("$.checkpoint.economy.planning", error.Message));
        }
    }

    /// <summary>Validates a canonical revision stream, including immutable identity and lineage.</summary>
    private void RestoreRequest(PlanningRequest request)
    {
        ValidateTerms(request.Terms);
        foreach (PlanningTerms alternative in request.Alternatives)
            ValidateTerms(alternative);
        ArgumentOutOfRangeException.ThrowIfZero(request.Faction.Value);
        ArgumentOutOfRangeException.ThrowIfZero(request.Objective.Value);
        ulong id = request.Version.Id.Value;
        ulong revision = request.Version.Revision;
        if (!Enum.IsDefined(request.Role) || !Enum.IsDefined(request.Disposition) || !Enum.IsDefined(request.Consequence)
            || request.Predecessor is { } predecessor && (predecessor.Value >= id
                || !_current.TryGetValue(predecessor.Value, out PlanningRequest? prior)
                || prior.Faction != request.Faction || prior.Role != request.Role))
            throw new ArgumentException("A retained request has invalid identity or lineage.");

        if (id == checked(_lastRequestId + 1) && revision == 1)
        {
            _lastRequestId = id;
        }
        else if (id != _lastRequestId || !_current.TryGetValue(id, out PlanningRequest? previous)
            || revision != checked(previous.Version.Revision + 1)
            || previous.Faction != request.Faction || previous.Role != request.Role
            || previous.Objective != request.Objective || previous.Predecessor != request.Predecessor
            || CanAssess(previous.Disposition))
        {
            throw new ArgumentException("Retained planning request revisions must form a canonical history.");
        }

        Record(request with
        {
            Outcomes = Array.AsReadOnly(request.Outcomes.ToArray()),
            Alternatives = Array.AsReadOnly(request.Alternatives.ToArray()),
        });
    }
}
