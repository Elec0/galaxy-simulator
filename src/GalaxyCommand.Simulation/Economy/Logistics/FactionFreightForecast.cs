namespace GalaxyCommand.Simulation;

public sealed partial class LogisticsSystem
{
    /// <summary>
    /// Forecasts one continuation after a still-valid first-trip quote on the same committed view.
    /// The ship starts the continuation after unloading at the first destination. No job, reservation,
    /// or market entry is created. The optional quote budget covers revalidating the first trip
    /// and checking each prospective continuation. Transport still validates actual admission.
    /// </summary>
    public static FactionFreightAssessment AssessFactionFreightContinuation(
        FactionFreightOption previous,
        FactionFreightRequest request,
        TransportBoard board,
        Freighter freighter,
        InventoryRegistry inventories,
        ILogisticsNavigation navigation,
        TransportTiming timing,
        Func<ShipId, InventoryId, bool>? canUseEndpoint = null,
        Func<bool>? canSpendQuoteCheck = null)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfZero(request.Quantity.Units);

        FactionFreightBlocker? firstBlocker = FirstTripBlocker(previous, board, freighter, inventories, navigation,
            timing, canUseEndpoint, canSpendQuoteCheck, out bool exhausted);
        if (exhausted)
            return new([], null, BudgetExhausted: true);
        if (firstBlocker is { } stale)
            return new([], stale);
        if (!FitsProjectedDestination(previous, request, inventories))
            return new([], FactionFreightBlocker.DestinationCapacity);
        if (!FitsFactionFreightCargo(freighter, request, inventories))
            return new([], FactionFreightBlocker.InsufficientCargoCapacity);

        // Project only the position needed for the travel estimate. The actual freighter and cargo
        // remain owner state until the first trip completes.
        var projected = new Freighter(freighter.ShipId, previous.Request.DestinationLocationId, freighter.CargoInventoryId);
        var options = new List<FactionFreightOption>();
        FactionFreightBlocker blocker = FactionFreightBlocker.InsufficientSourceStock;
        foreach (SupplyOffer source in board.Supplies)
        {
            if (!IsFactionFreightSource(source, request, inventories)
                || !FitsProjectedSource(previous, request, source, inventories))
                continue;

            if (canSpendQuoteCheck?.Invoke() == false)
                return FinishFactionFreightQuotes(options, blocker, budgetExhausted: true);

            FactionFreightOption? option = EstimateFactionFreight(request, projected, source, navigation,
                timing, previous.DeliveredAt, canUseEndpoint, out FactionFreightBlocker reason);
            if (option is null)
                blocker = LaterBlocker(blocker, reason);
            else
                options.Add(option);
        }

        return FinishFactionFreightQuotes(options, blocker);
    }

    /// <summary>Revalidates the first quote so stale work cannot free fictitious stock or room.</summary>
    private static FactionFreightBlocker? FirstTripBlocker(
        FactionFreightOption previous,
        TransportBoard board,
        Freighter freighter,
        InventoryRegistry inventories,
        ILogisticsNavigation navigation,
        TransportTiming timing,
        Func<ShipId, InventoryId, bool>? canUseEndpoint,
        Func<bool>? canSpendQuoteCheck,
        out bool exhausted)
    {
        exhausted = false;
        if (freighter.ShipId != previous.ShipId)
            return FactionFreightBlocker.NoEligibleFreighter;
        if (freighter.ActiveJobId is not null)
            return FactionFreightBlocker.NoAvailableFreighter;
        if (!HasFactionFreightDestination(previous.Request, inventories))
            return FactionFreightBlocker.DestinationCapacity;
        if (!FitsFactionFreightCargo(freighter, previous.Request, inventories))
            return FactionFreightBlocker.InsufficientCargoCapacity;
        if (previous.Request.Quantity == Quantity.Zero || board.GetSupply(previous.OfferId) is not { } firstSource
            || !IsFactionFreightSource(firstSource, previous.Request, inventories))
            return FactionFreightBlocker.InsufficientSourceStock;

        if (canSpendQuoteCheck?.Invoke() == false)
        {
            exhausted = true;
            return null;
        }

        FactionFreightOption? current = EstimateFactionFreight(previous.Request, freighter, firstSource, navigation,
            timing, previous.StartsAt, canUseEndpoint, out FactionFreightBlocker blocker);
        if (current is null)
            return blocker;

        return current == previous ? null : FactionFreightBlocker.DeliveryWindow;
    }

    /// <summary>Applies the first trip's unload and pickup before checking the second destination.</summary>
    private static bool FitsProjectedDestination(FactionFreightOption previous, FactionFreightRequest request,
        InventoryRegistry inventories)
    {
        if (inventories.Get(request.DestinationInventoryId) is not { Custody: not InventoryCustody.Unclaimed } destination)
            return false;

        // Compute from occupancy because a disabled store can already exceed its active intake limit.
        UInt128 occupied = (UInt128)destination.UsedCapacity.Units + destination.ReservedCapacity.Units + request.Quantity.Units;
        if (destination.Id == previous.Request.DestinationInventoryId)
            occupied += previous.Request.Quantity.Units;
        if (destination.Id == previous.SourceInventoryId)
            occupied -= previous.Request.Quantity.Units;

        return occupied <= destination.EffectiveIntakeCapacity.Units;
    }

    /// <summary>Uses only advertised stock and counts a pickup once across offers into the same pool.</summary>
    private static bool FitsProjectedSource(FactionFreightOption previous, FactionFreightRequest request,
        SupplyOffer source, InventoryRegistry inventories)
    {
        ulong priorDraw = source.InventoryId == previous.SourceInventoryId && request.MaterialId == previous.Request.MaterialId
            ? previous.Request.Quantity.Units : 0;
        ulong priorOfferUse = source.Id == previous.OfferId ? previous.Request.Quantity.Units : 0;
        return (UInt128)request.Quantity.Units + priorOfferUse <= source.Remaining.Units
            && (UInt128)request.Quantity.Units + priorDraw <= inventories.Get(source.InventoryId)!.Available(request.MaterialId).Units;
    }
}
