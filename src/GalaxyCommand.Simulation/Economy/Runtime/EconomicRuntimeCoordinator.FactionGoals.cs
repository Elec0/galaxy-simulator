using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

public sealed partial class EconomicRuntimeCoordinator
{
    /// <summary>Reads configured outcomes from their current owners and reconciles outstanding work once per goal.</summary>
    private void EvaluateFactionGoals(FactionPlanningDomain planning, SimulationTime now)
    {
        IReadOnlyList<PlanningGoalPolicy> policies = planning.Goals.CapturePolicies();
        if (policies.Count == 0) return;

        IReadOnlyList<PlanningRequest> requests = planning.CaptureRequests();
        PlanningGoalEvidence[] evidence = policies.Select(CaptureGoalEvidence).ToArray();
        PlanningGoalWorkEvidence[] work = requests.Where(request => FactionPlanningDomain.CanAssess(request.Disposition)
                || request.Disposition == PlanningRequestDisposition.Admitted)
            .Where(request => FactionPlanningDomain.LatestWorkTime(request) >= now
                || FactionPlanningDomain.LatestWorkTime(request) is null)
            .Select(request => new PlanningGoalWorkEvidence(request.Objective, request.Version,
                CaptureOutstandingWork(planning, request))).ToArray();
        PlanningGoalEvaluation evaluation = planning.Goals.Evaluate(now, evidence, work);
        foreach (PlanningGoalClosure closed in evaluation.Closed)
        {
            foreach (PlanningRequest request in requests.Where(request =>
                         request.Objective == closed.Objective && planning.IsCurrent(request.Version)))
            {
                planning.SetDisposition(request.Version, closed.Reason switch
                {
                    PlanningGoalStatus.Completed => PlanningRequestDisposition.Satisfied,
                    PlanningGoalStatus.DeadlineMissed => PlanningRequestDisposition.Unfulfilled,
                    _ => PlanningRequestDisposition.Withdrawn,
                });
            }
        }

        foreach (InitialPlanningRequest request in evaluation.Requests)
            planning.Submit(request.Faction, request.Role, request.Objective, request.Terms,
                request.ReviewBy, request.Outcomes, request.Alternatives, request.Consequence);
    }

    /// <summary>Uses committed inventory to measure local delivery and production output goals.</summary>
    private PlanningGoalEvidence CaptureGoalEvidence(PlanningGoalPolicy policy)
    {
        (InventoryId inventory, MaterialId material) = policy.Work switch
        {
            FreightPlanningTerms freight => (freight.DestinationInventory, freight.Material),
            ProductionPlanningTerms production when _productionLines.TryGetValue(production.Facility,
                out ProductionLine? line) => (line.InventoryId, production.Output),
            _ => default,
        };

        if (!HasPlanningInventoryAccess(policy.Key.Faction, inventory))
            return new(policy.Key, Quantity.Zero, PlanningGoalBlocker.MissingAccess);

        return new(policy.Key, _inventories.Get(inventory)!.Stored(material));
    }

    /// <summary>Counts exact in-flight quantities and pending requests without repeating work already supplied.</summary>
    private Quantity CaptureOutstandingWork(FactionPlanningDomain planning, PlanningRequest request)
    {
        if (planning.FindTransportAdmission(request.Version.Id) is { } freight
            && _transportBoard.GetJob(freight.Job) is { } trip)
        {
            return trip.Status is TransportJobStatus.Completed or TransportJobStatus.FailedBeforeLoading
                or TransportJobStatus.Cancelled ? Quantity.Zero : trip.Quantity;
        }
        if (planning.FindProductionAdmission(request.Version.Id) is { } production
            && _productionLines.GetValueOrDefault(production.Facility)?.GetJob(production.Job) is { } job)
        {
            return job.Status is ProductionJobStatus.Completed or ProductionJobStatus.Cancelled
                ? Quantity.Zero : job.Recipe.OutputQuantity;
        }
        return request.Terms switch
        {
            FreightPlanningTerms terms => terms.Quantity,
            ProductionPlanningTerms terms => terms.MinimumQuantity ?? new Quantity(1),
            _ => Quantity.Zero,
        };
    }
}
