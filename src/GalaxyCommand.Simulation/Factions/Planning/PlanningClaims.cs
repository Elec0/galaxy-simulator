using System.Collections.Immutable;

namespace GalaxyCommand.Simulation.Factions.Planning;

/// <summary>
/// A prospective use of an owner-managed resource from a single work step.
/// </summary>
public abstract record PlanningClaim
{
    public string? WorkStep { get; init; }
}

/// <summary>An owner's capacity that can serve one work step at a time.</summary>
public abstract record ExclusiveOccupancyClaim(SimulationTime From, SimulationTime Until) : PlanningClaim
{
    internal abstract (PlanningOccupancyOwner Owner, ulong Key) Resource { get; }
}

internal enum PlanningOccupancyOwner
{
    Transport,
    Production,
}

/// <summary>
/// Exclusive use of a transport-owned ship during a half-open interval.
/// </summary>
public sealed record ShipOccupancyClaim(ShipId Ship, SimulationTime From, SimulationTime Until)
    : ExclusiveOccupancyClaim(From, Until)
{
    internal override (PlanningOccupancyOwner Owner, ulong Key) Resource => (PlanningOccupancyOwner.Transport, Ship.Value);
}

/// <summary>Exclusive use of one production facility during a half-open interval.</summary>
public sealed record ProductionFacilityOccupancyClaim(FacilityId Facility, SimulationTime From, SimulationTime Until)
    : ExclusiveOccupancyClaim(From, Until)
{
    internal override (PlanningOccupancyOwner Owner, ulong Key) Resource => (PlanningOccupancyOwner.Production, Facility.Value);
}

/// <summary>
/// A timed draw from an inventory-owned pool of one material.
/// </summary>
public sealed record InventoryConsumptionClaim(
    InventoryId Inventory,
    MaterialId Material,
    Quantity Amount,
    SimulationTime At) : PlanningClaim;

/// <summary>A delivery that occupies inventory intake capacity starting at its arrival.</summary>
public sealed record InventoryIntakeClaim(InventoryId Inventory, Quantity Amount, SimulationTime At) : PlanningClaim;

public readonly record struct PlanningStockReceipt(SimulationTime At, Quantity Amount);

/// <summary>
/// An inventory owner's committed view of free stock and usable scheduled receipts.
/// </summary>
public sealed record PlanningStockPool(
    InventoryId Inventory,
    MaterialId Material,
    Quantity Available,
    ImmutableArray<PlanningStockReceipt> Receipts = default);

/// <summary>Owner-reported intake room after commitments omitted from the claim set.</summary>
public sealed record PlanningIntakePool(InventoryId Inventory, Quantity Available);

public enum PlanningClaimFailure
{
    None,
    InvalidClaim,
    ExclusiveOccupancy,
    StockViewMissing,
    StockShortage,
    IntakeViewMissing,
    IntakeShortage,
}

public readonly record struct PlanningClaimCheck(
    PlanningClaimFailure Failure,
    PlanningClaim? Claim = null,
    SimulationTime? At = null,
    Quantity Shortfall = default)
{
    public bool Feasible => Failure == PlanningClaimFailure.None;
}

public sealed record PlanningClaimGroup(string Key, ImmutableArray<PlanningClaim> Claims);

public static class PlanningClaims
{
    /// <summary>
    /// Checks the combined candidate and still-valid committed claims against one owner view.
    /// Stock and intake pools subtract existing reservations that are absent from
    /// <paramref name="committed"/>. Include each committed use exactly once.
    /// </summary>
    public static PlanningClaimCheck Check(
        IEnumerable<PlanningClaim> claims,
        IEnumerable<PlanningStockPool>? stock = null,
        IEnumerable<PlanningClaim>? committed = null,
        IEnumerable<PlanningIntakePool>? intake = null)
    {
        PlanningClaim[] allClaims = claims.Concat(committed ?? []).ToArray();
        var occupancyGroups = allClaims.OfType<ExclusiveOccupancyClaim>()
            .GroupBy(claim => claim.Resource)
            .OrderBy(group => group.Key.Owner)
            .ThenBy(group => group.Key.Key);

        foreach (var group in occupancyGroups)
        {
            PlanningClaimCheck check = CheckOccupancy(group);
            if (!check.Feasible)
                return check;
        }

        var stockByPool = (stock ?? []).ToDictionary(pool => (pool.Inventory, pool.Material));
        var drawsByPool = allClaims.OfType<InventoryConsumptionClaim>()
            .GroupBy(claim => (claim.Inventory, claim.Material))
            .OrderBy(group => group.Key.Inventory.Value)
            .ThenBy(group => group.Key.Material.Value);

        foreach (var draws in drawsByPool)
        {
            InventoryConsumptionClaim[] ordered = draws.OrderBy(draw => draw.At)
                .ThenBy(draw => draw.Amount.Units)
                .ThenBy(draw => draw.WorkStep, StringComparer.Ordinal)
                .ToArray();
            if (!stockByPool.TryGetValue(draws.Key, out PlanningStockPool? pool))
                return new(PlanningClaimFailure.StockViewMissing, ordered[0], ordered[0].At);
            PlanningClaimCheck check = CheckInventory(ordered, pool);
            if (!check.Feasible)
                return check;
        }

        var intakeByInventory = (intake ?? []).ToDictionary(pool => pool.Inventory);
        foreach (var deliveries in allClaims.OfType<InventoryIntakeClaim>()
                     .GroupBy(claim => claim.Inventory).OrderBy(group => group.Key.Value))
        {
            InventoryIntakeClaim[] ordered = deliveries.OrderBy(delivery => delivery.At)
                .ThenBy(delivery => delivery.Amount.Units)
                .ThenBy(delivery => delivery.WorkStep, StringComparer.Ordinal)
                .ToArray();
            if (!intakeByInventory.TryGetValue(deliveries.Key, out PlanningIntakePool? pool))
                return new(PlanningClaimFailure.IntakeViewMissing, ordered[0], ordered[0].At);
            PlanningClaimCheck check = CheckIntake(ordered, pool);
            if (!check.Feasible)
                return check;
        }

        // Future claim kinds need an owner check before they can participate.
        PlanningClaim? unsupported = allClaims.FirstOrDefault(
            claim => claim is not (ExclusiveOccupancyClaim or InventoryConsumptionClaim or InventoryIntakeClaim));
        return unsupported is null ? default : new(PlanningClaimFailure.InvalidClaim, unsupported);
    }

    /// <summary>
    /// Groups individually feasible choices that can affect each other's resource feasibility.
    /// A stock group can be linked by an oversubscribed prefix even when every pair fits.
    /// </summary>
    public static ImmutableArray<ImmutableArray<string>> GroupInteracting(
        IEnumerable<PlanningClaimGroup> groups,
        IEnumerable<PlanningStockPool>? stock = null,
        IEnumerable<PlanningClaim>? committed = null,
        IEnumerable<PlanningIntakePool>? intake = null)
    {
        PlanningClaimGroup[] ordered = groups.OrderBy(group => group.Key, StringComparer.Ordinal).ToArray();
        var links = new ClaimLinks(ordered.Select(group => group.Key));
        var linkedClaims = ordered.Where(group => !group.Claims.IsDefaultOrEmpty)
            .SelectMany(group => group.Claims.Select(claim => (group.Key, Claim: claim)))
            .ToArray();
        var occupancy = linkedClaims.Where(item => item.Claim is ExclusiveOccupancyClaim)
            .Select(item => (item.Key, Claim: (ExclusiveOccupancyClaim)item.Claim))
            .GroupBy(item => item.Claim.Resource);

        foreach (var resource in occupancy)
            LinkOverlappingOccupancy(resource, links);

        var pools = (stock ?? []).ToDictionary(pool => (pool.Inventory, pool.Material));
        PlanningClaim[] ownerClaims = (committed ?? []).ToArray();
        var committedDraws = ownerClaims.OfType<InventoryConsumptionClaim>()
            .ToLookup(claim => (claim.Inventory, claim.Material));
        var draws = linkedClaims.Where(item => item.Claim is InventoryConsumptionClaim)
            .Select(item => (item.Key, Claim: (InventoryConsumptionClaim)item.Claim))
            .GroupBy(item => (item.Claim.Inventory, item.Claim.Material));

        foreach (var poolDraws in draws)
        {
            if (pools.TryGetValue(poolDraws.Key, out PlanningStockPool? pool))
                LinkOversubscribedRequests(poolDraws.Select(item => new TimedUse(item.Key, item.Claim.At, item.Claim.Amount))
                    .Concat(committedDraws[poolDraws.Key].Select(claim => new TimedUse(null, claim.At, claim.Amount))),
                    pool.Available, pool.Receipts, links);
        }

        var intakeByInventory = (intake ?? []).ToDictionary(pool => pool.Inventory);
        var committedIntakes = ownerClaims.OfType<InventoryIntakeClaim>().ToLookup(claim => claim.Inventory);
        var deliveries = linkedClaims.Where(item => item.Claim is InventoryIntakeClaim)
            .Select(item => (item.Key, Claim: (InventoryIntakeClaim)item.Claim))
            .GroupBy(item => item.Claim.Inventory);
        foreach (var arrivals in deliveries)
        {
            if (intakeByInventory.TryGetValue(arrivals.Key, out PlanningIntakePool? pool))
                LinkOversubscribedRequests(arrivals.Select(item => new TimedUse(item.Key, item.Claim.At, item.Claim.Amount))
                    .Concat(committedIntakes[arrivals.Key].Select(claim => new TimedUse(null, claim.At, claim.Amount))),
                    pool.Available, [], links);
        }

        return ordered.Select(group => group.Key)
            .GroupBy(links.Root, StringComparer.Ordinal)
            .Select(group => group.ToImmutableArray())
            .ToImmutableArray();
    }

    /// <summary>Links only intervals with simultaneous occupancy of the same resource.</summary>
    private static void LinkOverlappingOccupancy(IEnumerable<(string Key, ExclusiveOccupancyClaim Claim)> claims, ClaimLinks links)
    {
        var ordered = claims.OrderBy(item => item.Claim.From).ThenBy(item => item.Key, StringComparer.Ordinal).ToArray();
        var longest = ordered[0];
        foreach (var trip in ordered.AsSpan(1))
        {
            if (trip.Claim.From < longest.Claim.Until)
                links.Join(longest.Key, trip.Key);
            if (trip.Claim.Until > longest.Claim.Until)
                longest = trip;
        }
    }

    /// <summary>
    /// Links candidate contributors only when uses at or before a boundary exceed committed
    /// capacity. An owner-scheduled stock receipt can make a later use independent.
    /// </summary>
    private static void LinkOversubscribedRequests(
        IEnumerable<TimedUse> uses,
        Quantity availableNow,
        ImmutableArray<PlanningStockReceipt> futureReceipts,
        ClaimLinks links)
    {
        var ordered = uses.GroupBy(use => use.At)
            .OrderBy(group => group.Key);
        PlanningStockReceipt[] receipts = futureReceipts.IsDefault
            ? []
            : futureReceipts.OrderBy(receipt => receipt.At).ToArray();
        var participants = new HashSet<string>(StringComparer.Ordinal);
        var unlinked = new List<string>();
        string? linked = null;
        UInt128 drawn = 0;
        UInt128 available = availableNow.Units;
        int nextReceipt = 0;
        foreach (var boundary in ordered)
        {
            while (nextReceipt < receipts.Length && receipts[nextReceipt].At <= boundary.Key)
                available += receipts[nextReceipt++].Amount.Units;

            foreach (var draw in boundary)
            {
                drawn += draw.Amount.Units;
                if (draw.Key is not null && participants.Add(draw.Key))
                    unlinked.Add(draw.Key);
            }

            if (drawn > available && unlinked.Count != 0)
            {
                linked ??= unlinked[0];
                foreach (string participant in unlinked)
                    links.Join(linked, participant);
                unlinked.Clear();
            }
        }
    }

    /// <summary>Reports the first interval crossing in canonical start order.</summary>
    private static PlanningClaimCheck CheckOccupancy(IEnumerable<ExclusiveOccupancyClaim> claims)
    {
        SimulationTime? release = null;
        foreach (ExclusiveOccupancyClaim claim in claims.OrderBy(claim => claim.From)
                     .ThenBy(claim => claim.Until)
                     .ThenBy(claim => claim.WorkStep, StringComparer.Ordinal))
        {
            if (claim.Resource.Key == 0 || claim.From >= claim.Until)
                return new(PlanningClaimFailure.InvalidClaim, claim, claim.From);
            if (release is SimulationTime end && claim.From < end)
                return new(PlanningClaimFailure.ExclusiveOccupancy, claim, claim.From);
            release = claim.Until;
        }

        return default;
    }

    /// <summary>Checks that every retained delivery fits the owner's available intake room.</summary>
    private static PlanningClaimCheck CheckIntake(IEnumerable<InventoryIntakeClaim> deliveries, PlanningIntakePool pool)
    {
        ulong remaining = pool.Available.Units;
        foreach (InventoryIntakeClaim delivery in deliveries)
        {
            if (delivery.Inventory.Value == 0 || delivery.Amount.Units == 0)
                return new(PlanningClaimFailure.InvalidClaim, delivery, delivery.At);
            if (delivery.Amount.Units > remaining)
                return new(PlanningClaimFailure.IntakeShortage, delivery, delivery.At, new(delivery.Amount.Units - remaining));
            remaining -= delivery.Amount.Units;
        }

        return default;
    }

    private readonly record struct TimedUse(string? Key, SimulationTime At, Quantity Amount);

    /// <summary>Checks every draw against the stock that has become usable at its simulation time.</summary>
    private static PlanningClaimCheck CheckInventory(
        IEnumerable<InventoryConsumptionClaim> draws,
        PlanningStockPool pool)
    {
        PlanningStockReceipt[] receipts = pool.Receipts.IsDefault
            ? []
            : pool.Receipts.OrderBy(receipt => receipt.At).ToArray();
        UInt128 remaining = pool.Available.Units;
        int nextReceipt = 0;
        foreach (InventoryConsumptionClaim draw in draws)
        {
            if (draw.Inventory.Value == 0 || draw.Material.Value == 0 || draw.Amount.Units == 0)
                return new(PlanningClaimFailure.InvalidClaim, draw, draw.At);

            while (nextReceipt < receipts.Length && receipts[nextReceipt].At <= draw.At)
                remaining += receipts[nextReceipt++].Amount.Units;

            ulong requested = draw.Amount.Units;
            if (remaining < requested)
                return new(PlanningClaimFailure.StockShortage, draw, draw.At, new(requested - (ulong)remaining));

            remaining -= requested;
        }

        return default;
    }

    private sealed class ClaimLinks(IEnumerable<string> keys)
    {
        private readonly Dictionary<string, string> _parents = keys.ToDictionary(key => key, StringComparer.Ordinal);

        /// <summary>Returns the canonical representative and collapses links traversed on later lookups.</summary>
        public string Root(string key)
        {
            string root = key;
            while (root != _parents[root])
                root = _parents[root];
            while (key != root)
            {
                string parent = _parents[key];
                _parents[key] = root;
                key = parent;
            }
            return root;
        }

        /// <summary>Uses the lesser key as representative so link order cannot affect the result.</summary>
        public void Join(string left, string right)
        {
            string a = Root(left);
            string b = Root(right);
            int order = StringComparer.Ordinal.Compare(a, b);
            if (order < 0)
                _parents[b] = a;
            else if (order > 0)
                _parents[a] = b;
        }
    }
}
