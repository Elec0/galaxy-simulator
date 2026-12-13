namespace GalaxyCommand.Simulation;

internal readonly record struct PlanningStockDraw(
    InventoryId InventoryId,
    MaterialId MaterialId,
    Quantity Quantity);

internal readonly record struct PlanningStockShortfall(PlanningStockDraw Draw, Quantity Available);

public sealed partial class InventoryRegistry
{
    /// <summary>Checks total immediate draws against stock still available after existing reservations.</summary>
    internal PlanningStockShortfall? CheckPlanningDraws(IEnumerable<PlanningStockDraw> draws)
    {
        var remaining = new Dictionary<(InventoryId, MaterialId), Quantity>();
        foreach (PlanningStockDraw draw in draws)
        {
            var key = (draw.InventoryId, draw.MaterialId);
            if (!remaining.TryGetValue(key, out Quantity available))
            {
                available = Get(draw.InventoryId) is { Custody: not InventoryCustody.Unclaimed } inventory
                    ? inventory.Available(draw.MaterialId)
                    : Quantity.Zero;
            }

            if (draw.Quantity > available)
            {
                return new(draw, available);
            }

            remaining[key] = available.Subtract(draw.Quantity);
        }

        return null;
    }
}

public sealed partial class Inventory
{
    /// <summary>Preflights all outgoing admission ages before any selected job or trip acquires a claim.</summary>
    internal bool CanAdmitPlanningDraws(ulong count) =>
        count == 0 || _nextOutgoingAdmissionSequence is { } next && count - 1 <= ulong.MaxValue - next;

    /// <summary>Tests current room after the group's input consumption. Completion still revalidates intake.</summary>
    internal bool CanStorePlanningOutputs(IEnumerable<Recipe> recipes, IEnumerable<PlanningStockDraw> draws,
        Quantity otherIntake = default)
    {
        UInt128 used = (UInt128)UsedCapacity.Units + ReservedCapacity.Units + otherIntake.Units;
        foreach (PlanningStockDraw draw in draws)
        {
            // The material facade maps one unit of stock to one unit of capacity.
            used -= draw.Quantity.Units;
        }

        foreach (Recipe recipe in recipes)
        {
            if (_materialCompatibility is not null && _materialCompatibility.Get(recipe.OutputMaterial) is null)
            {
                return false;
            }

            used += recipe.OutputQuantity.Units;
        }

        return used <= EffectiveIntakeCapacity.Units;
    }
}
