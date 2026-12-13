namespace GalaxyCommand.Simulation;

/// <summary>The exact shipment Logistics may assess for a faction request.</summary>
public sealed record FactionFreightRequest(
    InventoryId DestinationInventoryId,
    LocationId DestinationLocationId,
    MaterialId MaterialId,
    Quantity Quantity,
    SimulationTime? LatestDelivery = null,
    InventoryId? RequiredSourceInventoryId = null);

/// <summary>A freight option with its stock source and estimated ship occupancy interval.</summary>
public sealed record FactionFreightOption(
    FactionFreightRequest Request,
    ShipId ShipId,
    SupplyOfferId OfferId,
    InventoryId SourceInventoryId,
    LocationId SourceLocationId,
    SimulationTime StartsAt,
    SimulationTime DeliveredAt);

/// <summary>The most advanced requirement the assessment could reach across eligible alternatives.</summary>
public enum FactionFreightBlocker
{
    DestinationCapacity,
    NoEligibleFreighter,
    NoAvailableFreighter,
    InsufficientCargoCapacity,
    InsufficientSourceStock,
    AccessDenied,
    RouteUnavailable,
    DeliveryWindow,
}

/// <summary>Verified options in stable order, with an unresolved result when the quote budget runs out.</summary>
public sealed record FactionFreightAssessment(
    IReadOnlyList<FactionFreightOption> Options,
    FactionFreightBlocker? Blocker,
    bool BudgetExhausted = false);

public sealed partial class LogisticsSystem
{
    /// <summary>
    /// Evaluates one exact shipment against committed state. The caller supplies its authorized
    /// freighters and endpoint access for this decision. An optional budget charges before route
    /// and access checks. The assessment creates no market entries.
    /// </summary>
    public static FactionFreightAssessment AssessFactionFreight(
        TransportBoard board,
        IEnumerable<Freighter> eligibleFreighters,
        InventoryRegistry inventories,
        ILogisticsNavigation navigation,
        TransportTiming timing,
        FactionFreightRequest request,
        SimulationTime now,
        Func<ShipId, InventoryId, bool>? canUseEndpoint = null,
        Func<bool>? canSpendQuoteCheck = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfZero(request.Quantity.Units);
        if (!HasFactionFreightDestination(request, inventories))
        {
            return new([], FactionFreightBlocker.DestinationCapacity);
        }

        Freighter[] freighters = eligibleFreighters.OrderBy(ship => ship.ShipId.Value).ToArray();
        SupplyOffer[] sources = board.Supplies.Where(offer => IsFactionFreightSource(offer, request, inventories)).ToArray();
        var options = new List<FactionFreightOption>();
        FactionFreightBlocker blocker = FactionFreightBlocker.NoEligibleFreighter;
        foreach (Freighter freighter in freighters)
        {
            if (freighter.ActiveJobId is not null)
            {
                blocker = LaterBlocker(blocker, FactionFreightBlocker.NoAvailableFreighter);
                continue;
            }

            if (!FitsFactionFreightCargo(freighter, request, inventories))
            {
                blocker = LaterBlocker(blocker, FactionFreightBlocker.InsufficientCargoCapacity);
                continue;
            }

            blocker = LaterBlocker(blocker, FactionFreightBlocker.InsufficientSourceStock);
            foreach (SupplyOffer source in sources)
            {
                if (canSpendQuoteCheck?.Invoke() == false)
                {
                    return FinishFactionFreightQuotes(options, blocker, budgetExhausted: true);
                }

                FactionFreightOption? option = EstimateFactionFreight(request, freighter, source, navigation,
                    timing, now, canUseEndpoint, out FactionFreightBlocker reason);
                if (option is null)
                {
                    blocker = LaterBlocker(blocker, reason);
                }
                else
                {
                    options.Add(option);
                }
            }
        }

        return FinishFactionFreightQuotes(options, blocker);
    }

    /// <summary>Retains verified quotes and reports a blocker only when all prospective checks were available.</summary>
    private static FactionFreightAssessment FinishFactionFreightQuotes(List<FactionFreightOption> options,
        FactionFreightBlocker blocker, bool budgetExhausted = false) => new(
        options.Count == 0 ? [] : Array.AsReadOnly(options.OrderBy(option => option.DeliveredAt)
            .ThenBy(option => option.ShipId.Value).ThenBy(option => option.OfferId.Value).ToArray()),
        options.Count == 0 && !budgetExhausted ? blocker : null,
        budgetExhausted);

    /// <summary>
    /// Reserves and starts only the selected shipment. Changed capacity, authority, stock, or
    /// route rejects the selection without publishing ordinary freight demand.
    /// </summary>
    public static TransportJobId? TryAdmitFactionFreight(
        FactionFreightOption selected,
        TransportBoard board,
        TransportIdSequences ids,
        IdSequence<ReservationId> reservationIds,
        ShipRegistry ships,
        InventoryRegistry inventories,
        ILogisticsNavigation navigation,
        TransportTiming timing,
        SimulationTime now,
        Func<ShipId, InventoryId, bool>? canUseEndpoint = null)
    {
        if (!CanAdmitFactionFreight(selected, board, ids, reservationIds, ships, inventories,
                navigation, timing, now, canUseEndpoint))
        {
            return null;
        }

        return board.CommitFactionFreight(selected, ids, reservationIds, ships.GetFreighter(selected.ShipId)!,
            inventories, now);
    }

    /// <summary>
    /// Preflights the exact selected option, including the owner allocations required to commit it.
    /// A plan with multiple selected shipments also checks their aggregate claims before publishing.
    /// </summary>
    internal static bool CanAdmitFactionFreight(
        FactionFreightOption selected,
        TransportBoard board,
        TransportIdSequences ids,
        IdSequence<ReservationId> reservationIds,
        ShipRegistry ships,
        InventoryRegistry inventories,
        ILogisticsNavigation navigation,
        TransportTiming timing,
        SimulationTime now,
        Func<ShipId, InventoryId, bool>? canUseEndpoint = null)
        => RevalidateFactionFreight(selected, board, ships, inventories, navigation, timing, now, canUseEndpoint)
            && board.CanCommitFactionFreight(selected, ids, reservationIds, inventories);

    /// <summary>Checks a simultaneous group against cumulative stock, destination space, and allocator headroom.</summary>
    internal static bool CanAdmitFactionFreightGroup(
        IReadOnlyList<FactionFreightOption> selected,
        TransportBoard board,
        TransportIdSequences ids,
        IdSequence<ReservationId> reservationIds,
        ShipRegistry ships,
        InventoryRegistry inventories,
        ILogisticsNavigation navigation,
        TransportTiming timing,
        SimulationTime now,
        Func<ShipId, InventoryId, bool>? canUseEndpoint = null,
        ulong priorReservationCount = 0)
    {
        if (selected.Count == 0)
        {
            return reservationIds.CanAllocate(priorReservationCount);
        }

        if ((ulong)selected.Count > ulong.MaxValue - priorReservationCount
            || !board.CanAllocateFactionFreightGroup(ids, selected.Count)
            || !reservationIds.CanAllocate(priorReservationCount + (ulong)selected.Count)
            || !reservationIds.TryPeek(out ReservationId firstReservation)
            || inventories.CheckPlanningDraws(selected.Select(option => new PlanningStockDraw(
                option.SourceInventoryId, option.Request.MaterialId, option.Request.Quantity))) is not null)
        {
            return false;
        }

        var usedShips = new HashSet<ShipId>();
        var offerStock = new Dictionary<SupplyOfferId, UInt128>();
        var destinationSpace = new Dictionary<InventoryId, UInt128>();
        var reservationCounts = new Dictionary<InventoryId, ulong>();
        for (int index = 0; index < selected.Count; index++)
        {
            FactionFreightOption option = selected[index];
            if (!usedShips.Add(option.ShipId)
                || !RevalidateFactionFreight(option, board, ships, inventories, navigation, timing, now, canUseEndpoint))
            {
                return false;
            }

            var reservation = new ReservationId(firstReservation.Value + priorReservationCount + (ulong)index);
            Inventory source = inventories.Get(option.SourceInventoryId)!;
            Inventory destination = inventories.Get(option.Request.DestinationInventoryId)!;
            ulong quantity = option.Request.Quantity.Units;
            ulong outgoingCount = reservationCounts.GetValueOrDefault(source.Id) + 1;
            if (!source.CanAdmitPlanningDraws(outgoingCount)
                || source.GetReservation(reservation) is not null || source.GetPhysicalReservation(reservation) is not null
                || !AddClaim(offerStock, option.OfferId, quantity, board.GetSupply(option.OfferId)!.Remaining.Units)
                || !AddClaim(destinationSpace, destination.Id, quantity, destination.RemainingCapacity.Units))
            {
                return false;
            }

            reservationCounts[source.Id] = outgoingCount;
        }

        return true;
    }

    /// <summary>Accumulates a claim without overflowing when several legal individual quantities share its resource.</summary>
    private static bool AddClaim<TKey>(Dictionary<TKey, UInt128> claims, TKey key, ulong quantity, ulong available)
        where TKey : notnull
    {
        UInt128 total = claims.GetValueOrDefault(key) + quantity;
        claims[key] = total;
        return total <= available;
    }

    private static bool RevalidateFactionFreight(
        FactionFreightOption selected,
        TransportBoard board,
        ShipRegistry ships,
        InventoryRegistry inventories,
        ILogisticsNavigation navigation,
        TransportTiming timing,
        SimulationTime now,
        Func<ShipId, InventoryId, bool>? canUseEndpoint)
    {
        FactionFreightRequest request = selected.Request;
        return selected.StartsAt == now && request.Quantity > Quantity.Zero
            && ships.GetFreighter(selected.ShipId) is { ActiveJobId: null } freighter
            && board.GetSupply(selected.OfferId) is { } source
            && HasFactionFreightDestination(request, inventories)
            && FitsFactionFreightCargo(freighter, request, inventories)
            && IsFactionFreightSource(source, request, inventories)
            && EstimateFactionFreight(request, freighter, source, navigation, timing, now, canUseEndpoint, out _) == selected;
    }

    private static bool HasFactionFreightDestination(FactionFreightRequest request, InventoryRegistry inventories) =>
        inventories.Get(request.DestinationInventoryId) is { } destination
        && destination.Custody is not InventoryCustody.Unclaimed
        && destination.RemainingCapacity >= request.Quantity;

    private static bool FitsFactionFreightCargo(Freighter freighter, FactionFreightRequest request, InventoryRegistry inventories) =>
        inventories.Get(freighter.CargoInventoryId) is { } cargo && cargo.RemainingCapacity >= request.Quantity;

    private static bool IsFactionFreightSource(SupplyOffer offer, FactionFreightRequest request, InventoryRegistry inventories) =>
        offer.MaterialId == request.MaterialId
        && offer.InventoryId != request.DestinationInventoryId
        && (request.RequiredSourceInventoryId is null || request.RequiredSourceInventoryId == offer.InventoryId)
        && offer.Remaining >= request.Quantity
        && inventories.Get(offer.InventoryId) is { } inventory
        && inventory.Custody is not InventoryCustody.Unclaimed
        && inventory.Available(request.MaterialId) >= request.Quantity;

    /// <summary>Uses the expected load completion time as the departure time for the delivery leg.</summary>
    private static FactionFreightOption? EstimateFactionFreight(
        FactionFreightRequest request,
        Freighter freighter,
        SupplyOffer source,
        ILogisticsNavigation navigation,
        TransportTiming timing,
        SimulationTime now,
        Func<ShipId, InventoryId, bool>? canUseEndpoint,
        out FactionFreightBlocker blocker)
    {
        blocker = FactionFreightBlocker.AccessDenied;
        if (canUseEndpoint is not null
            && (!canUseEndpoint(freighter.ShipId, source.InventoryId)
                || !canUseEndpoint(freighter.ShipId, request.DestinationInventoryId)))
        {
            return null;
        }

        blocker = FactionFreightBlocker.RouteUnavailable;
        LogisticsTravelEstimate? toSource = navigation.Estimate(freighter.ShipId, freighter.LocationId, source.LocationId, now);
        if (toSource is null)
        {
            return null;
        }

        blocker = FactionFreightBlocker.DeliveryWindow;
        if (EndOfFreightLeg(now, toSource, timing, request.Quantity, TravelTarget.Source) is not { } loadedAt
            || request.LatestDelivery is { } latest && loadedAt > latest)
        {
            return null;
        }

        blocker = FactionFreightBlocker.RouteUnavailable;
        LogisticsTravelEstimate? toDestination = navigation.Estimate(freighter.ShipId, source.LocationId, request.DestinationLocationId, loadedAt);
        if (toDestination is null)
        {
            return null;
        }

        blocker = FactionFreightBlocker.DeliveryWindow;
        return EndOfFreightLeg(loadedAt, toDestination, timing, request.Quantity, TravelTarget.Destination) is { } deliveredAt
            && (request.LatestDelivery is not { } cutoff || deliveredAt <= cutoff)
                ? new(request, freighter.ShipId, source.Id, source.InventoryId, source.LocationId, now, deliveredAt)
                : null;
    }

    /// <summary>An unrepresentable completion time rules out the option without aborting the entire assessment.</summary>
    private static SimulationTime? EndOfFreightLeg(SimulationTime start, LogisticsTravelEstimate travel,
        TransportTiming timing, Quantity quantity, TravelTarget target)
    {
        try
        {
            SimulationDuration transfer = target == TravelTarget.Source
                ? timing.LoadingDuration(quantity)
                : timing.UnloadingDuration(quantity);
            return start.Add(travel.Duration).Add(transfer);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static FactionFreightBlocker LaterBlocker(FactionFreightBlocker left, FactionFreightBlocker right) =>
        (int)left > (int)right ? left : right;
}
