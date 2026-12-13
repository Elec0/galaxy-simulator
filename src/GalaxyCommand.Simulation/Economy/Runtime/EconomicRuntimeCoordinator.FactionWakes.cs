using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

public sealed partial class EconomicRuntimeCoordinator
{
    /// <summary>Samples cheap committed owner facts without re-running route search or council evaluation.</summary>
    private Dictionary<PlanningDependencyKey, PlanningDependency>.ValueCollection CapturePlanningDependencies(
        FactionPlanningDomain planning, PlanningRequest request, SimulationTime now,
        PlanningAssessmentBlocker? blocker = null)
    {
        var dependencies = new Dictionary<PlanningDependencyKey, PlanningDependency>();
        void Add(PlanningDependencyKind kind, ulong owner, ulong subject, ulong value)
        {
            var key = new PlanningDependencyKey(kind, owner, subject);
            dependencies[key] = new(key, value);
        }

        CouncilGovernment government = planning.GovernmentFor(request.Faction);
        PlanningAssessmentBlocker previous = blocker ?? planning.Assessments.Find(request.Version)?.Blocker ?? PlanningAssessmentBlocker.None;
        Add(PlanningDependencyKind.CouncilGovernment, request.Faction.Value, (ulong)government.AvailableRoles,
            (ulong)government.Style * 4 + (ulong)(government.Chair is { } chair ? (int)chair + 1 : 0));
        foreach (PlanningTerms terms in request.Alternatives.Prepend(request.Terms))
        {
            if (terms is FreightPlanningTerms freight)
            {
                Freighter[] ships = CaptureFactionFreighters(planning, request.Faction).ToArray();
                foreach (Freighter ship in ships)
                    Add(PlanningDependencyKind.Freighter, ship.ShipId.Value, 0, ship.ActiveJobId?.Value ?? 0);
                if (previous is PlanningAssessmentBlocker.NoEligibleFreighter or PlanningAssessmentBlocker.NoAvailableFreighter)
                    continue;

                Add(PlanningDependencyKind.Navigation, freight.Destination.Value, 0, _navigation.PlanningRevision);
                Add(PlanningDependencyKind.InventoryIntake, freight.DestinationInventory.Value, 0,
                    AvailablePlanningIntake(freight.DestinationInventory).Units);
                SupplyOffer[] offers = _transportBoard.Supplies.Where(offer => offer.MaterialId == freight.Material
                    && offer.InventoryId != freight.DestinationInventory
                    && (freight.SourceInventory is null || offer.InventoryId == freight.SourceInventory)).ToArray();
                foreach (SupplyOffer offer in offers)
                {
                    Add(PlanningDependencyKind.SupplyOffer, offer.Id.Value, 0, offer.Remaining.Units);
                    Add(PlanningDependencyKind.InventoryStock, offer.InventoryId.Value, freight.Material.Value,
                        _inventories.Get(offer.InventoryId)?.Available(freight.Material).Units ?? 0);
                }
                foreach (Freighter ship in ships)
                {
                    if (ship.ActiveJobId is not null) continue;
                    Add(PlanningDependencyKind.FreighterPosition, ship.ShipId.Value, 0, ship.LocationId.Value);
                    Add(PlanningDependencyKind.FreighterCargo, ship.ShipId.Value, 0,
                        _inventories.Get(ship.CargoInventoryId)?.RemainingCapacity.Units ?? 0);
                    foreach (InventoryId endpoint in offers.Select(offer => offer.InventoryId).Append(freight.DestinationInventory))
                        Add(PlanningDependencyKind.EndpointAccess, ship.ShipId.Value, endpoint.Value,
                            CheckFactionEndpointAccess(ship.ShipId, endpoint) ? 1UL : 0UL);
                    if (CaptureFactionDirectionAuthority?.Invoke(ship.ShipId) is not { } authority) continue;
                    foreach (PlanningDirectionSelection direction in planning.Directions.CaptureForShip(authority, now))
                        Add(PlanningDependencyKind.Commitment, direction.Direction.Version.Id.Value, ship.ShipId.Value,
                            direction.Direction.Version.Revision);
                }
            }
            else if (terms is ProductionPlanningTerms production
                && _productionLines.TryGetValue(production.Facility, out ProductionLine? line))
            {
                Add(PlanningDependencyKind.ProductionFacility, line.FacilityId.Value,
                    line.IsProviderAvailable ? 1UL : 0UL, line.ActiveJob?.Id.Value ?? 0);
                Add(PlanningDependencyKind.InventoryIntake, line.InventoryId.Value, 0, AvailablePlanningIntake(line.InventoryId).Units);
                if (PlanningRecipes.TryGetValue(line.FacilityId, out Recipe? recipe))
                {
                    Add(PlanningDependencyKind.ProductionRecipe, line.FacilityId.Value, recipe.OutputMaterial.Value,
                        recipe.OutputQuantity.Units);
                    foreach (MaterialId material in recipe.Inputs.Keys)
                        Add(PlanningDependencyKind.InventoryStock, line.InventoryId.Value, material.Value,
                            _inventories.Get(line.InventoryId)?.Available(material).Units ?? 0);
                }
            }
        }
        return dependencies.Values;
    }

    /// <summary>Records the resolved outcome and the post-admission owner facts for the next wake.</summary>
    private void RecordPlanningAssessments(FactionPlanningDomain planning,
        List<(PlanningRequest Request, PlanningAssessmentBlocker Blocker, bool Continue)> evaluated, List<PlanningBid> verified,
        TransportTiming timing, SimulationTime now)
    {
        foreach (var (original, blocker, continuation) in evaluated)
        {
            PlanningRequest current = planning.Find(original.Version)!;
            PlanningAssessmentBlocker reason = current.Disposition switch
            {
                PlanningRequestDisposition.Deferred => PlanningAssessmentBlocker.CouncilDeferred,
                PlanningRequestDisposition.Blocked when blocker == PlanningAssessmentBlocker.None =>
                    PlanningAssessmentBlocker.AdmissionRejected,
                PlanningRequestDisposition.Admitted => PlanningAssessmentBlocker.None,
                _ => blocker,
            };
            SimulationTime? wake = new[] { current.ReviewBy, FactionPlanningDomain.LatestWorkTime(current),
                EarliestProvenExpiry(current, timing),
                continuation && now.Milliseconds < ulong.MaxValue ? new SimulationTime(now.Milliseconds + 1) : null }
                .Where(time => time > now).Min();
            planning.Assessments.Record(new(current.Version, now, reason,
                CapturePlanningDependencies(planning, current, now, reason).ToArray(), wake,
                verified.Where(bid => bid.Request.Version == current.Version).DistinctBy(bid => bid.Group.Key)
                    .Select(CapturePlanningOption).ToArray()));
        }
    }

    /// <summary>
    /// Uses unavoidable handling or production time, without assuming the currently estimated route
    /// is the quickest route that could ever recover. Equality at the last dispatch remains legal.
    /// </summary>
    private SimulationTime? EarliestProvenExpiry(PlanningRequest request, TransportTiming timing)
    {
        SimulationTime lastProof = SimulationTime.Zero;
        foreach (PlanningTerms terms in request.Alternatives.Prepend(request.Terms))
        {
            UInt128 duration;
            SimulationTime? deadline;
            if (terms is FreightPlanningTerms freight)
            {
                deadline = freight.LatestDelivery;
                Quantity remaining = Planning!.RemainingFreightQuantity(request.Version.Id, freight);
                try
                {
                    duration = (UInt128)timing.LoadingDuration(remaining).Milliseconds
                        + timing.UnloadingDuration(remaining).Milliseconds;
                }
                catch (OverflowException)
                {
                    duration = UInt128.MaxValue;
                }
            }
            else if (terms is ProductionPlanningTerms production
                && _productionLines.TryGetValue(production.Facility, out ProductionLine? line)
                && PlanningRecipes.TryGetValue(production.Facility, out Recipe? recipe))
            {
                deadline = production.LatestCompletion;
                duration = ((UInt128)recipe.RequiredWork.Units * 1000 + line.Throughput.UnitsPerSecond - 1)
                    / line.Throughput.UnitsPerSecond;
            }
            else
                return null;

            if (deadline is not { } latest || latest.Milliseconds == ulong.MaxValue && duration == 0)
                return null;
            var proof = new SimulationTime(duration > latest.Milliseconds ? 0 : latest.Milliseconds - (ulong)duration + 1);
            if (proof > lastProof) lastProof = proof;
        }
        return lastProof;
    }

    private static PlanningAssessmentBlocker TranslateFreightBlocker(FactionFreightBlocker blocker) => blocker switch
    {
        FactionFreightBlocker.DestinationCapacity => PlanningAssessmentBlocker.DestinationCapacity,
        FactionFreightBlocker.NoEligibleFreighter => PlanningAssessmentBlocker.NoEligibleFreighter,
        FactionFreightBlocker.NoAvailableFreighter => PlanningAssessmentBlocker.NoAvailableFreighter,
        FactionFreightBlocker.InsufficientCargoCapacity => PlanningAssessmentBlocker.InsufficientCargoCapacity,
        FactionFreightBlocker.InsufficientSourceStock => PlanningAssessmentBlocker.InsufficientSourceStock,
        FactionFreightBlocker.AccessDenied => PlanningAssessmentBlocker.AccessDenied,
        FactionFreightBlocker.RouteUnavailable => PlanningAssessmentBlocker.RouteUnavailable,
        FactionFreightBlocker.DeliveryWindow => PlanningAssessmentBlocker.DeliveryWindow,
        _ => throw new ArgumentOutOfRangeException(nameof(blocker)),
    };

    private static PlanningAssessmentBlocker TranslateProductionBlocker(PlanningProductionFailure failure) => failure switch
    {
        PlanningProductionFailure.FacilityUnavailable => PlanningAssessmentBlocker.FacilityUnavailable,
        PlanningProductionFailure.RecipeUnavailable => PlanningAssessmentBlocker.RecipeUnavailable,
        PlanningProductionFailure.DeadlineMissed => PlanningAssessmentBlocker.ProductionDeadlineMissed,
        PlanningProductionFailure.InsufficientStock => PlanningAssessmentBlocker.InsufficientProductionStock,
        PlanningProductionFailure.OutputStorageUnavailable => PlanningAssessmentBlocker.OutputStorageUnavailable,
        _ => PlanningAssessmentBlocker.AdmissionRejected,
    };
}
