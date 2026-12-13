using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

public sealed partial class EconomicRuntimeCoordinator
{
    private IEnumerable<PlanningBid> AssessAuthorizedAlternatives(FactionPlanningDomain planning,
        PlanningRequest request, TransportTiming timing, SimulationTime now, Func<bool>? canSpendQuoteCheck = null) =>
        request.Alternatives.SelectMany(terms => AssessPlanningWork(planning, request, terms, timing, now,
            canSpendQuoteCheck: canSpendQuoteCheck))
            .DistinctBy(bid => bid.Group.Key);

    /// <summary>Spends one shared round and preserves original feasible work if the search finds no improvement.</summary>
    private (PlanningSchedule[] Schedules, bool Revised, bool Exhausted) TryReviseSchedule(FactionPlanningDomain planning,
        PlanningComponent component, CouncilDisputeGroup group, CouncilGovernment government,
        TransportTiming timing, SimulationTime now)
    {
        PlanningRequest[] requests = component.Bids.Select(bid => bid.Request)
            .DistinctBy(request => request.Version).ToArray();
        bool hasFallback = requests.Any(request => request.Alternatives.Count > 0);
        bool canSequence = requests.Count(request => request.Terms is FreightPlanningTerms) > 1;
        string? target = hasFallback ? "authorized-alternatives" : canSequence ? "sequence-freight" : null;
        SimulationTime latest = requests.Select(FactionPlanningDomain.LatestWorkTime)
            .Where(value => value.HasValue).Min() ?? new SimulationTime(ulong.MaxValue);
        bool sharedImportance = requests.SelectMany(request => request.Outcomes)
            .Any(outcome => outcome.Tier == CouncilOutcomeTier.EssentialOperation)
            || requests.Any(request => request.Consequence is PlanningConsequence.IrreversibleCommitment or PlanningConsequence.MajorMilestone);
        CouncilRoleAvailability material = requests.Where(request => request.Consequence == PlanningConsequence.MaterialToRole)
            .Aggregate(CouncilRoleAvailability.None, (roles, request) => roles | (request.Role switch
            {
                CouncilRole.Military => CouncilRoleAvailability.Military,
                CouncilRole.Industry => CouncilRoleAvailability.Industry,
                _ => CouncilRoleAvailability.Logistics,
            }));
        var opportunity = new CouncilRevisionOpportunity(
            group.DisputeIds.Any(id => planning.Disputes.Find(id)!.RevisionUsed), sharedImportance,
            material, target, now, latest);
        if (!CouncilPolicy.ShouldRequestRevision(government, opportunity)
            || !planning.Disputes.TrySpendRevision(group.DisputeIds))
            return (component.Schedules, false, false);

        int quoteAllowance = CouncilRevisionBudget.MaxSchedules;
        bool quoteExhausted = false;
        bool SpendQuote()
        {
            if (quoteAllowance > 0)
            {
                quoteAllowance--;
                return true;
            }
            quoteExhausted = true;
            return false;
        }

        PlanningBid[] candidates = component.Bids.Concat(requests.SelectMany(
                request => AssessAuthorizedAlternatives(planning, request, timing, now, SpendQuote)))
            .DistinctBy(bid => bid.Group.Key).ToArray();
        var originalKeys = component.Schedules.Select(schedule => schedule.Key).ToHashSet(StringComparer.Ordinal);
        // Enumerate without verifying drafts. Each expensive check is charged by the revision runner.
        PlanningSchedule[] toCheck = ProjectSequentialFreight(candidates, requests, timing, now, SpendQuote)
            .Concat(DraftRevisionSchedules(candidates))
            .Where(schedule => !originalKeys.Contains(schedule.Key))
            .DistinctBy(schedule => schedule.Key)
            .Take(CouncilRevisionBudget.MaxSchedules + 1).ToArray();
        PlanningBid[] affected = candidates.Concat(toCheck.SelectMany(schedule => schedule.Bids)).ToArray();
        PlanningStockPool[] stock = CapturePlanningStock(affected).ToArray();
        PlanningIntakePool[] intake = CapturePlanningIntake(affected).ToArray();
        CouncilRevisionResult revision = CouncilRevisionSearch.Evaluate(toCheck.Length, index =>
        {
            PlanningSchedule schedule = toCheck[index];
            return new(ForCouncil(schedule),
                [
                    new("claims", schedule.Key, () => PlanningClaims.Check(
                        schedule.Bids.SelectMany(bid => bid.Group.Claims), stock, intake: intake).Feasible),
                    new("economy-admission", schedule.Key, () => OwnerCanAdmitSchedule(schedule, timing, now)),
                ]);
        });
        var verified = revision.Verified.Select(option => option.Key).ToHashSet(StringComparer.Ordinal);
        return (component.Schedules.Concat(toCheck.Where(schedule => verified.Contains(schedule.Key)))
            .DistinctBy(schedule => schedule.Key).ToArray(), true, quoteExhausted || revision.BudgetExhausted);
    }

    /// <summary>Enumerates a canonical prefix of choices without evaluating owner compatibility.</summary>
    private static IEnumerable<PlanningSchedule> DraftRevisionSchedules(PlanningBid[] candidates)
    {
        PlanningBid[][] choices = candidates.GroupBy(bid => bid.Request.Version).Select(group => group.ToArray()).ToArray();
        int[] positions = new int[choices.Length];
        while (choices.Length != 0)
        {
            var selected = new List<PlanningBid>();
            for (int index = 0; index < choices.Length; index++)
            {
                if (positions[index] < choices[index].Length)
                    selected.Add(choices[index][positions[index]]);
            }
            if (selected.Count != 0) yield return CreateSchedule(selected.ToArray());

            // The final position for each request omits it, allowing verified partial paths
            // when no complete revision fits all of the original outcomes.
            int changed = choices.Length - 1;
            while (changed >= 0 && ++positions[changed] > choices[changed].Length)
            {
                positions[changed] = 0;
                changed--;
            }
            if (changed < 0) yield break;
        }
    }

    /// <summary>Builds owner-forecast continuations without reserving the next trip before its predecessor finishes.</summary>
    private IEnumerable<PlanningSchedule> ProjectSequentialFreight(PlanningBid[] bids, PlanningRequest[] requests,
        TransportTiming timing, SimulationTime now, Func<bool> canSpendQuoteCheck)
    {
        foreach (PlanningBid first in bids.Where(bid => bid.Freight is not null))
        {
            FactionFreightOption previous = first.Freight!;
            Freighter? ship = _ships.GetFreighter(previous.ShipId);
            if (ship is null || previous.DeliveredAt <= now) continue;
            foreach (PlanningRequest second in requests.Where(request => request.Version != first.Request.Version))
            {
                foreach (FreightPlanningTerms terms in second.Alternatives.Prepend(second.Terms).OfType<FreightPlanningTerms>())
                {
                    FactionFreightRequest? input = RemainingFreightRequest(Planning!, second, terms);
                    if (input is null) continue;
                    FactionFreightAssessment projected = LogisticsSystem.AssessFactionFreightContinuation(
                        previous, input, _transportBoard, ship, _inventories, _navigation, timing,
                        CheckFactionEndpointAccess, canSpendQuoteCheck);
                    foreach (FactionFreightOption option in projected.Options.Take(CouncilRevisionBudget.MaxSchedules))
                    {
                        string key = FormattableString.Invariant(
                            $"{second.Version.Id.Value:D20}.{second.Version.Revision:D20}/after/{first.Group.Key}/{option.OfferId.Value:D20}/{option.Request.Quantity.Units:D20}");
                        var follow = new PlanningBid(second, new(key,
                            [
                                new ShipOccupancyClaim(option.ShipId, option.StartsAt, option.DeliveredAt),
                                new InventoryConsumptionClaim(option.SourceInventoryId, terms.Material, input.Quantity, option.StartsAt),
                                new InventoryIntakeClaim(terms.DestinationInventory, input.Quantity, option.DeliveredAt),
                            ]), option.DeliveredAt, option, null);
                        yield return CreateSchedule([first, follow]);
                    }
                    if (projected.BudgetExhausted) yield break;
                }
            }
        }
    }

    /// <summary>Revalidates the selected future trip after its predecessor's physical completion commits.</summary>
    private bool TryContinueSelectedFreight(FactionPlanningDomain planning, PlanningRequest request,
        TransportTiming timing, SimulationTime now, List<ProductionCompletionProposal> productions)
    {
        if (planning.FindScheduledFreight(request.Version.Id) is not { } step)
            return false;
        TransportJob? prior = _transportBoard.GetJob(step.AfterJob);
        if (step.Version != request.Version
            || prior is null || prior.Status is TransportJobStatus.Cancelled or TransportJobStatus.FailedBeforeLoading)
        {
            planning.ForgetScheduledFreight(request.Version.Id);
            return false;
        }
        if (step.Option.StartsAt > now || prior.Status != TransportJobStatus.Completed)
            return true;

        planning.ForgetScheduledFreight(request.Version.Id);
        if (planning.FindDelegation(step.Option.ShipId) is not { } delegation
            || CanControlFactionFreighter?.Invoke(delegation) != true
            || _ships.GetFreighter(step.Option.ShipId) is not { } ship)
            return false;
        FactionFreightAssessment assessment = LogisticsSystem.AssessFactionFreight(_transportBoard, [ship],
            _inventories, _navigation, timing, step.Option.Request, now, CheckFactionEndpointAccess);
        FactionFreightOption? option = assessment.Options.FirstOrDefault(candidate =>
            candidate.SourceInventoryId == step.Option.SourceInventoryId);
        if (option is null)
            return false;
        var bid = new PlanningBid(request, new("scheduled",
            [new InventoryIntakeClaim(option.Request.DestinationInventoryId, option.Request.Quantity, option.DeliveredAt)]),
            option.DeliveredAt, option, null);
        if (!OwnerClaimsFitIndividually(bid)) return false;
        AdmitSchedule(planning, CreateSchedule([bid]), timing, now, productions);
        return true;
    }
}
