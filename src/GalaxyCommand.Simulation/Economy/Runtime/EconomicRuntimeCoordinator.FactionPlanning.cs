using System.Collections.Immutable;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

public sealed partial class EconomicRuntimeCoordinator
{
    internal FactionPlanningDomain? Planning { get; init; }

    internal IReadOnlyDictionary<FacilityId, Recipe> PlanningRecipes { get; init; } =
        new Dictionary<FacilityId, Recipe>();

    internal Func<FactionPlanningDelegation, bool>? CanControlFactionFreighter { get; set; }

    internal Func<ShipId, PlanningDirectionAuthority?>? CaptureFactionDirectionAuthority { get; set; }

    /// <summary>
    /// Assesses requests after publication and before ordinary assignment. Existing economy owners
    /// revalidate and commit the enabled subset of work at this ordered boundary.
    /// </summary>
    private List<ProductionCompletionProposal> ReconcileFactionPlanning(
        SimulationTime now, TransportTiming timing)
    {
        if (Planning is not { } planning)
            return [];

        planning.Directions.ObserveExpiry(now);
        ApplyPendingDirectionReleases(planning, now);
        EvaluateFactionGoals(planning, now);
        var productions = new List<ProductionCompletionProposal>();
        foreach (var faction in planning.CaptureRequests().GroupBy(request => request.Faction)
                     .OrderBy(group => group.Key.Value))
        {
            var bids = new List<PlanningBid>();
            var evaluated = new List<(PlanningRequest Request, PlanningAssessmentBlocker Blocker, bool Continue)>();
            var emergency = new List<PlanningRequest>();
            var verified = new List<PlanningBid>();
            // Fold all owner outcomes before proposals read the wave, including direction released by a finished job.
            var retained = faction.Where(request => RetainTransportCommitment(planning, request, now)
                || RetainProductionCommitment(planning, request, now)).Select(request => request.Version).ToHashSet();
            foreach (PlanningRequest recorded in faction)
            {
                if (retained.Contains(recorded.Version))
                {
                    ExpireAdmittedNeed(planning, recorded, now);
                    continue;
                }
                PlanningRequest request = planning.Find(recorded.Version)!;
                if (!planning.IsCurrent(request.Version) || CloseExpiredRequest(planning, request, timing, now))
                    continue;
                if (TryContinueSelectedFreight(planning, request, timing, now, productions))
                    continue;
                if (!planning.Assessments.CanAssess(request.Version, now, CapturePlanningDependencies(planning, request, now)))
                    continue;

                PlanningAssessmentBlocker blocker = PlanningAssessmentBlocker.None;
                PlanningBid[] options = AssessPlanningWork(planning, request, request.Terms, timing, now,
                    reason => blocker = reason).ToArray();
                options = options.Where(OwnerClaimsFitIndividually).ToArray();
                if (options.Length == 0)
                    options = AssessAuthorizedAlternatives(planning, request, timing, now)
                        .Where(OwnerClaimsFitIndividually).ToArray();
                if (options.Length == 0)
                {
                    BlockRequest(planning, request, now);
                    emergency.Add(request);
                    evaluated.Add((request, blocker == PlanningAssessmentBlocker.None ? PlanningAssessmentBlocker.ResourceConflict : blocker, false));
                    continue;
                }
                bids.AddRange(options);
                evaluated.Add((request, PlanningAssessmentBlocker.None, false));
            }
            DecideAndAdmit(planning, faction.Key, bids, timing, now, productions, verified);
            var released = emergency.Where(request => ConsiderEmergencyFreightRelease(planning, request, timing, now))
                .Select(request => request.Version).ToHashSet();
            for (int index = 0; index < evaluated.Count; index++)
            {
                var item = evaluated[index];
                evaluated[index] = (item.Request, item.Blocker, released.Contains(item.Request.Version));
            }
            RecordPlanningAssessments(planning, evaluated, verified, timing, now);
        }
        return productions;
    }

    /// <summary>Resolves expiry before evaluating demand that its requester no longer needs.</summary>
    private bool CloseExpiredRequest(
        FactionPlanningDomain planning, PlanningRequest request, TransportTiming timing, SimulationTime now)
    {
        if (FactionPlanningDomain.LatestWorkTime(request) < now || EarliestProvenExpiry(request, timing) <= now)
            return planning.SetDisposition(request.Version, PlanningRequestDisposition.Unfulfilled);
        if (request.ReviewBy <= now)
            return planning.SetDisposition(request.Version, PlanningRequestDisposition.ReviewDue);
        return false;
    }

    /// <summary>Preserves council deferral until a relevant owner change makes new work possible.</summary>
    private static void BlockRequest(FactionPlanningDomain planning, PlanningRequest request, SimulationTime now) =>
        planning.SetDisposition(request.Version,
            FactionPlanningDomain.LatestWorkTime(request) == now ? PlanningRequestDisposition.Unfulfilled
            : request.Disposition == PlanningRequestDisposition.Deferred ? PlanningRequestDisposition.Deferred
            : PlanningRequestDisposition.Blocked);

    /// <summary>Closes a missed need after owner outcomes have settled, without releasing the admitted work.</summary>
    private static void ExpireAdmittedNeed(FactionPlanningDomain planning, PlanningRequest recorded, SimulationTime now)
    {
        if (planning.Find(recorded.Version) is not { Disposition: PlanningRequestDisposition.Admitted } request
            || FactionPlanningDomain.LatestWorkTime(request) is not { } cutoff || cutoff > now)
            return;
        planning.SetDisposition(request.Version, PlanningRequestDisposition.Unfulfilled);
    }

    /// <summary>Uses typed resource checks and only calls government policy when requests cannot all fit.</summary>
    private void DecideAndAdmit(FactionPlanningDomain planning, PrincipalId faction, List<PlanningBid> bids,
        TransportTiming timing, SimulationTime now, List<ProductionCompletionProposal> productions, List<PlanningBid> verified)
    {
        PlanningComponent[] components = GroupBids(bids).Select(group => CreateComponent(group, timing, now)).ToArray();
        var groups = planning.Disputes.Reconcile(faction,
            components.Where(component => component.Schedules.Length != 0 && component.Complete is null && component.Requests.Length > 1)
                .Select(component => component.Requests.AsEnumerable()),
            planning.CaptureRequests().Where(request => request.Faction == faction
                && (FactionPlanningDomain.CanAssess(request.Disposition)
                    || request.Disposition == PlanningRequestDisposition.Admitted)).Select(request => request.Version.Id));
        CouncilGovernment government = planning.GovernmentFor(faction);
        foreach (PlanningComponent component in components)
        {
            verified.AddRange(component.Schedules.SelectMany(schedule => schedule.Bids).DistinctBy(bid => bid.Group.Key));
            foreach (PlanningRequest request in component.Bids.Select(bid => bid.Request).DistinctBy(request => request.Version))
            {
                if (!component.Requests.Contains(request.Version.Id))
                    BlockRequest(planning, request, now);
            }
            if (component.Schedules.Length == 0)
                continue;
            PlanningSchedule? chosen = component.Complete;
            CouncilDisputeGroup? disputed = null;
            if (chosen is null)
            {
                CouncilDisputeGroup group = groups.Single(candidate => candidate.Requests.SequenceEqual(component.Requests));
                disputed = group;
                string evidence = CaptureDisputeEvidence(component, government, now);
                // A retry of the same choice would spend a council decision without changing feasible work.
                if (group.DisputeIds.All(id => planning.Disputes.Find(id)?.Decisions is { Count: > 0 } decisions
                    && decisions[^1].EvidenceKey == evidence))
                    continue;

                var (schedules, revised, exhausted) = TryReviseSchedule(planning, component, group, government, timing, now);
                PlanningBid[] options = schedules.SelectMany(schedule => schedule.Bids).DistinctBy(bid => bid.Group.Key).ToArray();
                verified.AddRange(options);
                CouncilDecision decision = CouncilPolicy.Decide(government, schedules.Select(ForCouncil));
                chosen = schedules.FirstOrDefault(schedule => schedule.Key == decision.Selected?.Key);
                planning.Disputes.RecordDecision(group, now, component.Bids.Select(bid => bid.Request.Version).Distinct(),
                    decision, chosen?.Bids.Select(bid => bid.Request.Version), revisionRequested: revised, evidenceKey: evidence,
                    revisionBudgetExhausted: exhausted, options: options.Select(CapturePlanningOption));
            }
            if (chosen is null)
                continue;

            var selected = chosen.Bids.Select(bid => bid.Request.Version).ToHashSet();
            foreach (PlanningRequest request in component.Bids.Select(bid => bid.Request).DistinctBy(request => request.Version))
            {
                if (component.Requests.Contains(request.Version.Id) && !selected.Contains(request.Version))
                    planning.SetDisposition(request.Version, PlanningRequestDisposition.Deferred);
            }
            AdmitSchedule(planning, chosen, timing, now, productions);
            if (disputed is not null && chosen.Bids.Length == component.Requests.Length
                && chosen.Bids.All(bid => planning.Find(bid.Request.Version)?.Disposition == PlanningRequestDisposition.Admitted))
                planning.Disputes.MarkResolved(disputed);
        }
    }

    /// <summary>Retains the material facts of a choice so simulation time alone does not reopen it.</summary>
    private static string CaptureDisputeEvidence(PlanningComponent component, CouncilGovernment government,
        SimulationTime now) => string.Join(";", component.Bids.Select(bid => FormattableString.Invariant(
            $"{bid.Group.Key}/{bid.ReadyAt.Milliseconds - now.Milliseconds}")))
        + $"|{government.Style}/{government.Chair}/{government.AvailableRoles}";

    /// <summary>Builds feasible partial options alongside any option serving the entire component.</summary>
    private PlanningComponent CreateComponent(PlanningBid[] bids, TransportTiming timing, SimulationTime now)
    {
        PlanningSchedule[] schedules = EnumerateSchedules(bids)
            .Where(schedule => OwnerCanAdmitSchedule(schedule, timing, now)).ToArray();
        PlanningRequestId[] requests = schedules.SelectMany(schedule => schedule.Bids).Select(bid => bid.Request.Version.Id).Distinct()
            .OrderBy(request => request.Value).ToArray();
        PlanningSchedule? complete = requests.Length == 1 ? schedules.FirstOrDefault()
            : schedules.FirstOrDefault(schedule => schedule.Bids.Length == requests.Length);
        return new(bids, requests, schedules, complete);
    }

    /// <summary>Joins components when any of their choices serve the same request.</summary>
    private IEnumerable<PlanningBid[]> GroupBids(List<PlanningBid> bids)
    {
        var byKey = bids.ToDictionary(bid => bid.Group.Key, StringComparer.Ordinal);
        var groups = new List<List<PlanningBid>>();
        foreach (ImmutableArray<string> component in PlanningClaims.GroupInteracting(
                     bids.Select(bid => bid.Group), CapturePlanningStock(bids), intake: CapturePlanningIntake(bids)))
        {
            List<PlanningBid> current = component.Select(key => byKey[key]).ToList();
            var requests = current.Select(bid => bid.Request.Version).ToHashSet();
            for (int index = groups.Count - 1; index >= 0; index--)
            {
                if (!groups[index].Any(bid => requests.Contains(bid.Request.Version))) continue;
                current.AddRange(groups[index]);
                groups.RemoveAt(index);
            }
            groups.Add(current);
        }
        return groups.Select(group => group.OrderBy(bid => bid.Group.Key, StringComparer.Ordinal).ToArray())
            .OrderBy(group => group[0].Group.Key, StringComparer.Ordinal);
    }

    /// <summary>
    /// Retains feasible single choices while checking a bounded, canonical prefix of combinations.
    /// Partial schedules may merge otherwise compatible bids inside one conflict component.
    /// </summary>
    private PlanningSchedule[] EnumerateSchedules(PlanningBid[] bids)
    {
        PlanningBid[][] byRequest = bids.GroupBy(bid => bid.Request.Version)
            .Select(group => group.ToArray()).ToArray();
        PlanningStockPool[] stock = CapturePlanningStock(bids).ToArray();
        PlanningIntakePool[] intake = CapturePlanningIntake(bids).ToArray();
        List<PlanningSchedule> schedules = bids.Select(bid => CreateSchedule([bid])).ToList();
        List<PlanningBid[]> combinations = [[]];
        int remainingChecks = 256;
        foreach (PlanningBid[] alternatives in byRequest)
        {
            var next = new List<PlanningBid[]>();
            foreach (PlanningBid[] prefix in combinations)
            {
                foreach (PlanningBid alternative in alternatives)
                {
                    if (remainingChecks-- <= 0) break;
                    PlanningBid[] candidate = [.. prefix, alternative];
                    if (PlanningClaims.Check(candidate.SelectMany(bid => bid.Group.Claims), stock, intake: intake).Feasible)
                        next.Add(candidate);
                }
                next.Add(prefix);
                if (remainingChecks <= 0 || next.Count >= 64) break;
            }
            combinations = next.Take(64).ToList();
            if (remainingChecks <= 0) break;
        }
        schedules.AddRange(combinations.Where(result => result.Length > 1).Select(CreateSchedule));
        return schedules.DistinctBy(schedule => schedule.Key).ToArray();
    }

    /// <summary>Reads each owner without committing anything or publishing ordinary market demand.</summary>
    private IEnumerable<PlanningBid> AssessPlanningWork(FactionPlanningDomain planning, PlanningRequest request,
        PlanningTerms terms, TransportTiming timing, SimulationTime now, Action<PlanningAssessmentBlocker>? reportBlocker = null,
        Func<bool>? canSpendQuoteCheck = null)
    {
        string key = FormattableString.Invariant($"{request.Version.Id.Value:D20}.{request.Version.Revision:D20}");
        if (terms is FreightPlanningTerms freight)
        {
            FactionFreightRequest? input = RemainingFreightRequest(planning, request, freight);
            if (input is null) yield break;
            FactionFreightAssessment assessment = LogisticsSystem.AssessFactionFreight(
                _transportBoard, CaptureFactionFreighters(planning, request.Faction),
                _inventories, _navigation, timing, input, now, CheckFactionEndpointAccess, canSpendQuoteCheck);
            if (assessment.Blocker is { } blocked)
                reportBlocker?.Invoke(TranslateFreightBlocker(blocked));
            foreach (FactionFreightOption option in assessment.Options)
            {
                if (!DirectionAllowsFreight(planning, request, option, now))
                {
                    reportBlocker?.Invoke(PlanningAssessmentBlocker.AccessDenied);
                    continue;
                }
                string optionKey = FormattableString.Invariant(
                    $"{key}/freight/{option.ShipId.Value:D20}/{option.OfferId.Value:D20}/{option.Request.Quantity.Units:D20}");
                yield return new(request, new PlanningClaimGroup(optionKey,
                    [
                        new ShipOccupancyClaim(option.ShipId, option.StartsAt, option.DeliveredAt),
                        new InventoryConsumptionClaim(option.SourceInventoryId, freight.Material, option.Request.Quantity, now),
                        new InventoryIntakeClaim(freight.DestinationInventory, option.Request.Quantity, option.DeliveredAt),
                    ]), option.DeliveredAt, option, null);
            }
        }
        else if (terms is ProductionPlanningTerms production
            && _productionLines.TryGetValue(production.Facility, out ProductionLine? line)
            && HasPlanningInventoryAccess(request.Faction, line.InventoryId))
        {
            if (canSpendQuoteCheck?.Invoke() == false) yield break;
            var input = new PlanningProductionRequest(production.Facility, production.Output,
                production.LatestCompletion, production.MinimumQuantity);
            PlanningProductionAssessment assessment = ProductionPlanningAdmission.Assess(
                _productionLines, PlanningRecipes, _inventories, [input], now);
            if (assessment.IsFeasible)
            {
                SimulationTime completion = assessment.Completions.Single().At;
                string optionKey = FormattableString.Invariant($"{key}/production/{production.Facility.Value:D20}");
                var claims = assessment.StockClaims.Select(draw =>
                    (PlanningClaim)new InventoryConsumptionClaim(draw.InventoryId, draw.MaterialId, draw.Quantity, now))
                    .Append(new ProductionFacilityOccupancyClaim(production.Facility, now, completion))
                    .ToList();
                Quantity output = PlanningRecipes[production.Facility].OutputQuantity;
                Quantity consumed = assessment.StockClaims.Where(draw => draw.InventoryId == line.InventoryId)
                    .Aggregate(Quantity.Zero, (total, draw) => total.Add(draw.Quantity));
                Quantity netIntake = output.Subtract(output.Min(consumed));
                if (netIntake != Quantity.Zero)
                    claims.Add(new InventoryIntakeClaim(line.InventoryId, netIntake, completion));
                yield return new(request, new PlanningClaimGroup(optionKey, claims.ToImmutableArray()), completion, null, input);
            }
            else
                reportBlocker?.Invoke(TranslateProductionBlocker(assessment.Failure));
        }
        else
            reportBlocker?.Invoke(PlanningAssessmentBlocker.FacilityUnavailable);
    }

    /// <summary>Submits a selected schedule as one group and records exact job identities on success.</summary>
    private void AdmitSchedule(FactionPlanningDomain planning, PlanningSchedule chosen, TransportTiming timing,
        SimulationTime now, List<ProductionCompletionProposal> productions)
    {
        if (chosen.Bids.Any(bid => !planning.IsCurrent(bid.Request.Version) || bid.Freight is { } option
            && (planning.FindDelegation(option.ShipId) is not { } delegation
                || CanControlFactionFreighter?.Invoke(delegation) != true
                || !DirectionAllowsFreight(planning, bid.Request, option, now))))
            return;

        PlanningBid[] freight = chosen.Bids.Where(bid => bid.Freight?.StartsAt <= now)
            .OrderBy(bid => bid.Freight!.ShipId.Value).ThenBy(bid => bid.Freight!.OfferId.Value).ToArray();
        PlanningBid[] production = chosen.Bids.Where(bid => bid.Production is not null)
            .OrderBy(bid => bid.Production!.FacilityId.Value).ToArray();
        PlanningProductionPreparation? prepared = PrepareProduction(production.Select(bid => bid.Production!).ToArray(), now);
        PlanningEconomyAdmissionResult result = PlanningEconomyAdmission.Admit(prepared,
            freight.Select(bid => bid.Freight!).ToArray(), CreateFreightContext(timing, now));
        if (!result.IsFeasible)
        {
            foreach (PlanningBid bid in chosen.Bids)
                BlockRequest(planning, bid.Request, now);
            return;
        }

        for (int index = 0; index < freight.Length; index++)
        {
            PlanningDirectionVersion? direction = PublishAdmittedFreightDirection(planning, freight[index], result.Freight[index], now);
            planning.RecordTransportAdmission(freight[index].Request.Version, result.Freight[index], direction, freight[index].Freight);
        }
        foreach (PlanningBid continuation in chosen.Bids.Where(bid => bid.Freight?.StartsAt > now))
        {
            FactionFreightOption option = continuation.Freight!;
            int index = Array.FindIndex(freight, bid => bid.Freight!.ShipId == option.ShipId);
            planning.ScheduleFreight(continuation.Request.Version, option, result.Freight[index]);
        }
        for (int index = 0; index < production.Length; index++)
        {
            ProductionCompletionProposal completion = result.Production[index];
            planning.RecordProductionAdmission(production[index].Request.Version, completion.FacilityId, completion.JobId);
        }
        productions.AddRange(result.Production);
    }

    /// <summary>Checks the current group; a later scheduled trip is separately validated when it starts.</summary>
    private bool OwnerCanAdmitSchedule(PlanningSchedule schedule, TransportTiming timing, SimulationTime now)
    {
        PlanningProductionPreparation? prepared = PrepareProduction(
            schedule.Bids.Select(bid => bid.Production).OfType<PlanningProductionRequest>().ToArray(), now);
        FactionFreightOption[] freight = schedule.Bids.Select(bid => bid.Freight).OfType<FactionFreightOption>()
            .Where(option => option.StartsAt <= now).ToArray();
        return PlanningEconomyAdmission.Check(prepared, freight, CreateFreightContext(timing, now))
            == PlanningEconomyAdmissionFailure.None;
    }

    private PlanningProductionPreparation? PrepareProduction(PlanningProductionRequest[] production, SimulationTime now) =>
        production.Length == 0 ? null : ProductionPlanningAdmission.Prepare(_productionLines, PlanningRecipes,
            _inventories, production, now, _productionIds, _reservationIds);

    private PlanningFreightAdmissionContext CreateFreightContext(TransportTiming timing, SimulationTime now) =>
        new(_transportBoard, _transportIds, _reservationIds, _ships, _inventories, _navigation, timing, now, CheckFactionEndpointAccess);

    /// <summary>Credits an owner completion once, keeping admitted orders independent of request revisions.</summary>
    private bool RetainTransportCommitment(FactionPlanningDomain planning, PlanningRequest request, SimulationTime now)
    {
        if (planning.FindTransportAdmission(request.Version.Id) is not { } admission)
            return false;
        TransportJob? job = _transportBoard.GetJob(admission.Job);
        if (job?.Status == TransportJobStatus.Completed)
        {
            CloseFreightDirection(planning, admission);
            if (!planning.HasFreightDeliveryCredit(job.Id))
                planning.RecordFreightDelivery(admission.Version, job, now);
            bool meetsCurrentTerms = request.Alternatives.Prepend(request.Terms).OfType<FreightPlanningTerms>()
                .Any(terms => planning.RemainingFreightQuantity(request.Version.Id, terms) == Quantity.Zero);
            if (meetsCurrentTerms && request.Disposition != PlanningRequestDisposition.Withdrawn)
                planning.SetDisposition(request.Version, PlanningRequestDisposition.Satisfied);
            else
                ReturnFailedAdmission(planning, request);
            planning.ForgetTransportAdmission(request.Version.Id);
            return meetsCurrentTerms;
        }
        if (job is null || job.Status is TransportJobStatus.Cancelled or TransportJobStatus.FailedBeforeLoading)
        {
            CloseFreightDirection(planning, admission);
            ReturnFailedAdmission(planning, request);
            planning.ForgetTransportAdmission(request.Version.Id);
            return false;
        }
        return true;
    }

    /// <summary>Allows the production owner to finish an already-admitted recipe before considering more work.</summary>
    private bool RetainProductionCommitment(FactionPlanningDomain planning, PlanningRequest request, SimulationTime now)
    {
        if (planning.FindProductionAdmission(request.Version.Id) is not { } admission)
            return false;
        ProductionJob? job = _productionLines.GetValueOrDefault(admission.Facility)?.GetJob(admission.Job);
        if (job is { Status: ProductionJobStatus.Completed })
        {
            bool meetsCurrentTerms = request.Alternatives.Prepend(request.Terms).OfType<ProductionPlanningTerms>().Any(terms =>
                terms.Facility == admission.Facility && terms.Output == job.Recipe.OutputMaterial
                && (terms.LatestCompletion is null || terms.LatestCompletion >= now)
                && (terms.MinimumQuantity is null || terms.MinimumQuantity.Value.Units <= job.Recipe.OutputQuantity.Units));
            if (meetsCurrentTerms && request.Disposition != PlanningRequestDisposition.Withdrawn)
                planning.SetDisposition(request.Version, PlanningRequestDisposition.Satisfied);
            else
                ReturnFailedAdmission(planning, request);
            planning.ForgetProductionAdmission(request.Version.Id);
            return meetsCurrentTerms;
        }
        if (job is null || job.Status == ProductionJobStatus.Cancelled)
        {
            ReturnFailedAdmission(planning, request);
            planning.ForgetProductionAdmission(request.Version.Id);
            return false;
        }
        return true;
    }

    /// <summary>Reopens only an outstanding admission when its owner reports failure.</summary>
    private static void ReturnFailedAdmission(FactionPlanningDomain planning, PlanningRequest request)
    {
        if (request.Disposition == PlanningRequestDisposition.Admitted)
            planning.SetDisposition(request.Version, PlanningRequestDisposition.Blocked);
    }

    /// <summary>Quotes only the quantity that remains after matching completed deliveries.</summary>
    private static FactionFreightRequest? RemainingFreightRequest(FactionPlanningDomain planning,
        PlanningRequest request, FreightPlanningTerms terms)
    {
        Quantity remaining = planning.RemainingFreightQuantity(request.Version.Id, terms);
        return remaining == Quantity.Zero ? null : new(terms.DestinationInventory, terms.Destination,
            terms.Material, remaining, terms.LatestDelivery, terms.SourceInventory);
    }

    /// <summary>Returns only live, explicitly delegated freighters the active controller still allows.</summary>
    private IEnumerable<Freighter> CaptureFactionFreighters(FactionPlanningDomain planning, PrincipalId faction) =>
        planning.Delegations(faction).Where(delegation => CanControlFactionFreighter?.Invoke(delegation) == true)
            .Select(delegation => _ships.GetFreighter(delegation.Ship)).OfType<Freighter>();

    /// <summary>Checks that the delegated faction may use both ends of its shipment.</summary>
    private bool CheckFactionEndpointAccess(ShipId ship, InventoryId endpoint) =>
        Planning?.FindDelegation(ship) is { } delegation && HasPlanningInventoryAccess(delegation.Faction, endpoint);

    /// <summary>Existing unbound economy facilities retain their configured access behavior.</summary>
    private bool HasPlanningInventoryAccess(PrincipalId faction, InventoryId endpoint) =>
        _inventories.Get(endpoint) is { } inventory
        && (inventory.Custody is null || inventory.Custody.ControllingPrincipalId == faction);

    /// <summary>Reads free stock since the owner has already deducted prior reservations.</summary>
    private IEnumerable<PlanningStockPool> CapturePlanningStock(IEnumerable<PlanningBid> bids) =>
        bids.SelectMany(bid => bid.Group.Claims.OfType<InventoryConsumptionClaim>())
            .Select(draw => (draw.Inventory, draw.Material)).Distinct()
            .Select(pool => new PlanningStockPool(pool.Inventory, pool.Material,
                _inventories.Get(pool.Inventory)?.Available(pool.Material) ?? Quantity.Zero));

    /// <summary>Excludes room already promised to a live transport or production job.</summary>
    private IEnumerable<PlanningIntakePool> CapturePlanningIntake(IEnumerable<PlanningBid> bids) =>
        bids.SelectMany(bid => bid.Group.Claims.OfType<InventoryIntakeClaim>())
            .Select(claim => claim.Inventory).Distinct()
            .Select(inventory => new PlanningIntakePool(inventory, AvailablePlanningIntake(inventory)));

    /// <summary>Accounts for retained incoming work exactly once whether or not the physical owner reserved room yet.</summary>
    private Quantity AvailablePlanningIntake(InventoryId id)
    {
        Quantity available = _inventories.Get(id)?.RemainingCapacity ?? Quantity.Zero;
        foreach (TransportJob job in _transportBoard.Jobs.Where(job => job.DestinationInventoryId == id
                     && job.DestinationCapacityReservationId is null && job.Status is not
                         (TransportJobStatus.Completed or TransportJobStatus.Cancelled or TransportJobStatus.FailedBeforeLoading)))
            available = available.Subtract(available.Min(job.Quantity));
        foreach (ProductionLine line in _productionLines.Values.Where(line => line.InventoryId == id))
        {
            if (line.ActiveJob is { Status: ProductionJobStatus.Running or ProductionJobStatus.CompletedAwaitingStorage } job)
                available = available.Subtract(available.Min(job.Recipe.OutputQuantity));
        }
        return available;
    }

    /// <summary>Checks one option against retained owner commitments before it reaches the council.</summary>
    private bool OwnerClaimsFitIndividually(PlanningBid bid) =>
        PlanningClaims.Check(bid.Group.Claims, CapturePlanningStock([bid]), intake: CapturePlanningIntake([bid])).Feasible;

    private static PlanningSchedule CreateSchedule(PlanningBid[] bids) =>
        new(string.Join("+", bids.Select(bid => bid.Group.Key)), bids);

    private static PlanningOptionAssessment CapturePlanningOption(PlanningBid bid) =>
        new(bid.Request.Version, bid.Group.Key, bid.ReadyAt, bid.Group.Claims, bid.Freight);

    private static CouncilOption ForCouncil(PlanningSchedule schedule) =>
        new(schedule.Key, schedule.Bids.SelectMany(bid => bid.Request.Outcomes).ToImmutableArray(),
            schedule.Bids.GroupBy(bid => bid.Request.Role).Select(role => new CouncilRoleEffect(role.Key,
                role.Select(bid => new CouncilObjectiveEffect(
                    FormattableString.Invariant($"{bid.Request.Objective.Value}"), 0,
                    bid.Request.Outcomes.Select(outcome => (CouncilOutcomeTier?)outcome.Tier).Min(),
                    1, 0, bid.ReadyAt)).ToImmutableArray())).ToImmutableArray());

    private sealed record PlanningComponent(PlanningBid[] Bids, PlanningRequestId[] Requests,
        PlanningSchedule[] Schedules, PlanningSchedule? Complete);

    private sealed record PlanningSchedule(string Key, PlanningBid[] Bids);

    private sealed record PlanningBid(PlanningRequest Request, PlanningClaimGroup Group,
        SimulationTime ReadyAt, FactionFreightOption? Freight, PlanningProductionRequest? Production);
}
