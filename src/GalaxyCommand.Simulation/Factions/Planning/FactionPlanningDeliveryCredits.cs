namespace GalaxyCommand.Simulation.Factions.Planning;

/// <summary>A completed owner delivery and the exact faction request revision that admitted it.</summary>
internal sealed record PlanningFreightDeliveryCredit(
    PlanningRequestVersion Version,
    TransportJobId Job,
    InventoryId SourceInventoryId,
    InventoryId DestinationInventoryId,
    MaterialId MaterialId,
    Quantity Quantity,
    SimulationTime CompletedAt);

public sealed partial class FactionPlanningDomain
{
    private readonly Dictionary<TransportJobId, PlanningFreightDeliveryCredit> _freightDeliveryCredits = new();
    private readonly Dictionary<PlanningRequestId, List<PlanningFreightDeliveryCredit>> _freightDeliveriesByRequest = new();

    internal bool HasFreightDeliveryCredit(TransportJobId job) => _freightDeliveryCredits.ContainsKey(job);

    /// <summary>
    /// Records owner delivery once against the exact admission that started it. The current request
    /// may already have changed. A replay of the same completion is harmless after admission is forgotten.
    /// </summary>
    internal bool RecordFreightDelivery(PlanningRequestVersion version, TransportJob job, SimulationTime completedAt)
    {
        ArgumentNullException.ThrowIfNull(job);
        var credit = new PlanningFreightDeliveryCredit(version, job.Id, job.SourceInventoryId, job.DestinationInventoryId,
            job.MaterialId, job.Quantity, completedAt);
        if (_freightDeliveryCredits.TryGetValue(job.Id, out PlanningFreightDeliveryCredit? retained))
        {
            if (credit != retained)
                throw new InvalidOperationException("A transport job cannot report conflicting delivery credit.");
            return false;
        }

        if (FindTransportAdmission(version.Id) is not { } admission || admission.Version != version
            || admission.Job != job.Id || !MatchesOwnerDelivery(credit, job))
            throw new InvalidOperationException("A completed planning delivery must refer to its exact owner admission.");

        AddFreightDeliveryCredit(credit);
        return true;
    }

    /// <summary>
    /// Counts delivered stock across revisions of one need. Current terms choose which deliveries
    /// still qualify, including the actual completion time. Credit is capped at the current quantity.
    /// </summary>
    internal Quantity CreditedFreightQuantity(PlanningRequestId id, FreightPlanningTerms terms)
    {
        if (!_freightDeliveriesByRequest.TryGetValue(id, out List<PlanningFreightDeliveryCredit>? deliveries))
            return Quantity.Zero;

        ulong required = terms.Quantity.Units;
        ulong credited = 0;
        foreach (PlanningFreightDeliveryCredit delivery in deliveries)
        {
            if (delivery.DestinationInventoryId != terms.DestinationInventory || delivery.MaterialId != terms.Material
                || terms.SourceInventory is { } source && delivery.SourceInventoryId != source
                || terms.LatestDelivery is { } deadline && delivery.CompletedAt > deadline)
                continue;

            if (delivery.Quantity.Units >= required - credited)
                return terms.Quantity;
            credited += delivery.Quantity.Units;
        }

        return new Quantity(credited);
    }

    internal Quantity RemainingFreightQuantity(PlanningRequestId id, FreightPlanningTerms terms) =>
        terms.Quantity.Subtract(CreditedFreightQuantity(id, terms));

    internal IReadOnlyList<PlanningFreightDeliveryCredit> CaptureFreightDeliveryCredits() =>
        Array.AsReadOnly(_freightDeliveryCredits.Values.OrderBy(delivery => delivery.Job.Value).ToArray());

    /// <summary>
    /// Restores canonical credit records after request history and Transport have been restored.
    /// Rejects incomplete or conflicting owner links before writing any credit.
    /// </summary>
    internal void RestoreFreightDeliveryCredits(IReadOnlyList<PlanningFreightDeliveryCredit> credits, TransportBoard board)
    {
        if (_freightDeliveryCredits.Count != 0)
            throw new InvalidOperationException("Delivery credit must be restored into an empty ledger.");

        ulong previous = 0;
        foreach (PlanningFreightDeliveryCredit credit in credits)
        {
            if (credit.Job.Value <= previous || board.GetJob(credit.Job) is not { } job
                || board.GetDemand(job.DemandRequestId)?.FactionControlled != true || !MatchesOwnerDelivery(credit, job))
                throw new ArgumentException("Delivery credit does not match canonical owner job history.", nameof(credits));
            previous = credit.Job.Value;
        }

        foreach (PlanningFreightDeliveryCredit credit in credits)
            AddFreightDeliveryCredit(credit);
    }

    /// <summary>
    /// Validates a physical delivery against the terms that admitted it. A job may complete late or
    /// deliver just the remaining portion, so current eligibility is determined separately.
    /// </summary>
    private bool MatchesOwnerDelivery(PlanningFreightDeliveryCredit credit, TransportJob job)
    {
        if (job.Status != TransportJobStatus.Completed || credit.Job != job.Id
            || credit.CompletedAt < job.AssignedAt || credit.Quantity == Quantity.Zero || credit.Quantity != job.Quantity
            || credit.SourceInventoryId != job.SourceInventoryId || credit.DestinationInventoryId != job.DestinationInventoryId
            || credit.MaterialId != job.MaterialId
            || Find(credit.Version) is not { } admitted)
            return false;

        return admitted.Alternatives.Prepend(admitted.Terms).OfType<FreightPlanningTerms>().Any(terms =>
            terms.DestinationInventory == job.DestinationInventoryId && terms.Destination == job.DestinationLocationId
            && terms.Material == job.MaterialId && credit.Quantity <= terms.Quantity
            && (terms.SourceInventory is null || terms.SourceInventory == job.SourceInventoryId));
    }

    /// <summary>Keeps request lookups proportional to that need's deliveries while deduplicating globally by job.</summary>
    private void AddFreightDeliveryCredit(PlanningFreightDeliveryCredit credit)
    {
        _freightDeliveryCredits.Add(credit.Job, credit);
        if (!_freightDeliveriesByRequest.TryGetValue(credit.Version.Id, out List<PlanningFreightDeliveryCredit>? deliveries))
        {
            deliveries = [];
            _freightDeliveriesByRequest.Add(credit.Version.Id, deliveries);
        }

        deliveries.Add(credit);
    }
}
