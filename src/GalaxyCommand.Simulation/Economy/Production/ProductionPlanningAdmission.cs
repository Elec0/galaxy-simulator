using System.Collections.Immutable;

namespace GalaxyCommand.Simulation;

/// <summary>One required output through an authorized option at a configured facility.</summary>
internal sealed record PlanningProductionRequest(
    FacilityId FacilityId,
    MaterialId OutputMaterial,
    SimulationTime? Deadline,
    Quantity? MinimumQuantity = null);

internal enum PlanningProductionFailure
{
    None,
    FacilityUnavailable,
    RecipeUnavailable,
    DeadlineMissed,
    InsufficientStock,
    OutputStorageUnavailable,
    AdmissionUnavailable,
}

internal readonly record struct PlanningProductionCompletion(FacilityId FacilityId, SimulationTime At);

internal sealed record PlanningProductionAssessment(
    PlanningProductionFailure Failure,
    ImmutableArray<PlanningStockDraw> StockClaims,
    ImmutableArray<PlanningProductionCompletion> Completions)
{
    internal bool IsFeasible => Failure == PlanningProductionFailure.None;
}

internal sealed record PlanningProductionAdmissionResult(
    PlanningProductionFailure Failure,
    ImmutableArray<ProductionCompletionProposal> Completions)
{
    internal bool IsFeasible => Failure == PlanningProductionFailure.None;
}

/// <summary>Production owner's checked authority to start one group before another write at the same boundary.</summary>
internal sealed class PreparedPlanningProduction
{
    private readonly ImmutableArray<PreparedLine> _lines;
    private readonly IReadOnlyDictionary<FacilityId, ProductionLine> _registeredLines;
    private readonly IReadOnlyDictionary<FacilityId, Recipe> _configuredRecipes;
    private readonly InventoryRegistry _inventories;
    private readonly ProductionIdSequences _productionIds;
    private readonly IdSequence<ReservationId> _reservationIds;
    private readonly SimulationTime _now;
    private readonly IdSequenceCheckpoint _expectedProductionIds;
    private readonly IdSequenceCheckpoint _expectedReservationIds;

    internal PreparedPlanningProduction(ImmutableArray<PreparedLine> lines,
        IReadOnlyDictionary<FacilityId, ProductionLine> registeredLines,
        IReadOnlyDictionary<FacilityId, Recipe> configuredRecipes, InventoryRegistry inventories,
        ProductionIdSequences productionIds,
        IdSequence<ReservationId> reservationIds, SimulationTime now)
    {
        _lines = lines;
        _registeredLines = registeredLines;
        _configuredRecipes = configuredRecipes;
        _inventories = inventories;
        _productionIds = productionIds;
        _reservationIds = reservationIds;
        _now = now;
        _expectedProductionIds = productionIds.CaptureCheckpoint();
        _expectedReservationIds = reservationIds.CaptureCheckpoint();
    }

    internal sealed record PreparedLine(ProductionLine Line, Inventory Inventory, Recipe Recipe, Throughput Throughput);

    /// <summary>Revalidates staged owner references before other group effects are published.</summary>
    internal bool IsCurrent(InventoryRegistry inventories, IdSequence<ReservationId> reservationIds,
        SimulationTime now) =>
        ReferenceEquals(inventories, _inventories) && ReferenceEquals(reservationIds, _reservationIds)
        && now == _now && _expectedReservationIds == _reservationIds.CaptureCheckpoint()
        && _expectedProductionIds == _productionIds.CaptureCheckpoint()
        && _lines.All(step => ReferenceEquals(_registeredLines.GetValueOrDefault(step.Line.FacilityId), step.Line)
            && ReferenceEquals(_configuredRecipes.GetValueOrDefault(step.Line.FacilityId), step.Recipe)
            && ReferenceEquals(inventories.Get(step.Inventory.Id), step.Inventory)
            && step.Line.IsProviderAvailable && step.Line.ActiveJob is null && step.Line.Throughput == step.Throughput);

    /// <summary>Checks room for the whole group's expected production and inbound freight together.</summary>
    internal bool HasOutputStorage(IEnumerable<PlanningStockDraw> productionDraws,
        IReadOnlyDictionary<InventoryId, Quantity> freightIntake) =>
        _lines.GroupBy(step => step.Inventory).All(group => group.Key.CanStorePlanningOutputs(
            group.Select(step => step.Recipe), productionDraws.Where(draw => draw.InventoryId == group.Key.Id),
            freightIntake.GetValueOrDefault(group.Key.Id)));

    /// <summary>Publishes preflighted jobs and their ordinary completion effects within the same ordered commit.</summary>
    internal ImmutableArray<ProductionCompletionProposal> Commit()
    {
        var completions = ImmutableArray.CreateBuilder<ProductionCompletionProposal>(_lines.Length);
        foreach (PreparedLine work in _lines)
        {
            ProductionJobId jobId = work.Line.Enqueue(_productionIds, work.Recipe, repeat: false);
            SimulationTime completedAt = work.Line.PrepareActive(_reservationIds, work.Inventory, _now)
                ?? throw new InvalidOperationException("Prepared production lost an input during owner commit.");
            completions.Add(new(completedAt, work.Line.FacilityId, jobId, work.Line.ActiveJob!.Generation));
        }

        return completions.MoveToImmutable();
    }
}

internal sealed record PlanningProductionPreparation(
    PlanningProductionAssessment Assessment,
    PreparedPlanningProduction? Prepared);

/// <summary>Checks a selected production group against live facilities and aggregate station stock.</summary>
internal static class ProductionPlanningAdmission
{
    /// <summary>Reports committed-state readiness without enqueuing jobs or reserving inputs.</summary>
    internal static PlanningProductionAssessment Assess(
        IReadOnlyDictionary<FacilityId, ProductionLine> lines,
        IReadOnlyDictionary<FacilityId, Recipe> configuredRecipes,
        InventoryRegistry inventories,
        IReadOnlyCollection<PlanningProductionRequest> requests,
        SimulationTime now) =>
        Inspect(lines, configuredRecipes, inventories, requests, now).Assessment;

    /// <summary>Starts the whole group only when the production and inventory owners accept every claim.</summary>
    internal static PlanningProductionAdmissionResult Admit(
        IReadOnlyDictionary<FacilityId, ProductionLine> lines,
        IReadOnlyDictionary<FacilityId, Recipe> configuredRecipes,
        InventoryRegistry inventories,
        IReadOnlyCollection<PlanningProductionRequest> requests,
        SimulationTime now,
        ProductionIdSequences productionIds,
        IdSequence<ReservationId> reservationIds)
    {
        PlanningProductionPreparation preparation = Prepare(
            lines, configuredRecipes, inventories, requests, now, productionIds, reservationIds);
        return new(preparation.Assessment.Failure, preparation.Prepared?.Commit() ?? []);
    }

    /// <summary>Checks allocator and inventory admission limits before any owner in the group publishes work.</summary>
    internal static PlanningProductionPreparation Prepare(
        IReadOnlyDictionary<FacilityId, ProductionLine> lines,
        IReadOnlyDictionary<FacilityId, Recipe> configuredRecipes,
        InventoryRegistry inventories,
        IReadOnlyCollection<PlanningProductionRequest> requests,
        SimulationTime now,
        ProductionIdSequences productionIds,
        IdSequence<ReservationId> reservationIds)
    {
        (PlanningProductionAssessment assessment, ImmutableArray<PreparedPlanningProduction.PreparedLine> work) =
            Inspect(lines, configuredRecipes, inventories, requests, now);
        if (!assessment.IsFeasible)
        {
            return new(assessment, null);
        }

        if (!CanAllocate(work, assessment.StockClaims, productionIds, reservationIds))
        {
            return new(assessment with { Failure = PlanningProductionFailure.AdmissionUnavailable }, null);
        }

        return new(assessment, new(work, lines, configuredRecipes, inventories, productionIds, reservationIds, now));
    }

    /// <summary>Resolves only authored recipes; a scheduled group may use each idle facility once.</summary>
    private static (PlanningProductionAssessment Assessment, ImmutableArray<PreparedPlanningProduction.PreparedLine> Work) Inspect(
        IReadOnlyDictionary<FacilityId, ProductionLine> lines,
        IReadOnlyDictionary<FacilityId, Recipe> configuredRecipes,
        InventoryRegistry inventories,
        IReadOnlyCollection<PlanningProductionRequest> requests,
        SimulationTime now)
    {
        var seen = new HashSet<FacilityId>();
        var draws = ImmutableArray.CreateBuilder<PlanningStockDraw>();
        var completions = ImmutableArray.CreateBuilder<PlanningProductionCompletion>();
        var work = ImmutableArray.CreateBuilder<PreparedPlanningProduction.PreparedLine>();
        foreach (PlanningProductionRequest request in requests.OrderBy(request => request.FacilityId.Value))
        {
            if (!seen.Add(request.FacilityId)
                || !lines.TryGetValue(request.FacilityId, out ProductionLine? line)
                || !line.IsProviderAvailable || line.ActiveJob is not null
                || inventories.Get(line.InventoryId) is not { Custody: not InventoryCustody.Unclaimed } inventory)
            {
                return (new(PlanningProductionFailure.FacilityUnavailable, [], []), []);
            }

            if (!configuredRecipes.TryGetValue(request.FacilityId, out Recipe? recipe)
                || recipe.OutputMaterial != request.OutputMaterial
                || recipe.OutputQuantity < (request.MinimumQuantity ?? new Quantity(1)))
            {
                return (new(PlanningProductionFailure.RecipeUnavailable, [], []), []);
            }

            if (CompletionAt(line, recipe, now) is not { } completesAt
                || request.Deadline is { } deadline && completesAt > deadline)
            {
                return (new(PlanningProductionFailure.DeadlineMissed, [], []), []);
            }

            foreach ((MaterialId materialId, Quantity quantity) in recipe.Inputs)
            {
                if (quantity != Quantity.Zero)
                {
                    draws.Add(new(inventory.Id, materialId, quantity));
                }
            }

            completions.Add(new(line.FacilityId, completesAt));
            work.Add(new(line, inventory, recipe, line.Throughput));
        }

        ImmutableArray<PlanningStockDraw> claims = draws.ToImmutable();
        PlanningProductionFailure failure = inventories.CheckPlanningDraws(claims) is null
            ? PlanningProductionFailure.None
            : PlanningProductionFailure.InsufficientStock;
        if (failure == PlanningProductionFailure.None && work.GroupBy(step => step.Inventory).Any(group =>
            !group.Key.CanStorePlanningOutputs(
                group.Select(step => step.Recipe), claims.Where(draw => draw.InventoryId == group.Key.Id))))
        {
            failure = PlanningProductionFailure.OutputStorageUnavailable;
        }

        return (new(failure, claims, completions.ToImmutable()), work.ToImmutable());
    }

    /// <summary>Rejects work that cannot be represented on the authoritative timeline.</summary>
    private static SimulationTime? CompletionAt(ProductionLine line, Recipe recipe, SimulationTime now)
    {
        try
        {
            return now.Add(line.Throughput.DurationFor(recipe.RequiredWork));
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Guards the shared sequences against exhaustion or an already occupied candidate identity.</summary>
    private static bool CanAllocate(
        ImmutableArray<PreparedPlanningProduction.PreparedLine> work,
        ImmutableArray<PlanningStockDraw> claims,
        ProductionIdSequences productionIds,
        IdSequence<ReservationId> reservationIds)
    {
        if (!productionIds.CanAllocatePlanningJobs((ulong)work.Length)
            || !reservationIds.CanAllocate((ulong)claims.Length)
            || work.Select(step => step.Inventory).Distinct().Any(inventory =>
                !inventory.CanAdmitPlanningDraws((ulong)claims.Count(draw => draw.InventoryId == inventory.Id))))
        {
            return false;
        }

        productionIds.TryPeekPlanningJob(out ProductionJobId firstJob);
        reservationIds.TryPeek(out ReservationId firstReservation);
        ulong reservationOffset = 0;
        for (int index = 0; index < work.Length; index++)
        {
            PreparedPlanningProduction.PreparedLine step = work[index];
            if (step.Line.GetJob(new ProductionJobId(firstJob.Value + (ulong)index)) is not null)
            {
                return false;
            }

            foreach (Quantity quantity in step.Recipe.Inputs.Values)
            {
                if (quantity == Quantity.Zero)
                {
                    continue;
                }

                ReservationId id = new(firstReservation.Value + reservationOffset++);
                if (step.Inventory.GetReservation(id) is not null
                    || step.Inventory.GetPhysicalReservation(id) is not null)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
