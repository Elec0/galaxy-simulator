using System.Collections.Immutable;

namespace GalaxyCommand.Simulation;

internal sealed record PlanningFreightAdmissionContext(
    TransportBoard Board,
    TransportIdSequences TransportIds,
    IdSequence<ReservationId> ReservationIds,
    ShipRegistry Ships,
    InventoryRegistry Inventories,
    ILogisticsNavigation Navigation,
    TransportTiming Timing,
    SimulationTime Now,
    Func<ShipId, InventoryId, bool>? CanUseEndpoint = null);

internal enum PlanningEconomyAdmissionFailure
{
    None,
    ProductionUnavailable,
    FreightUnavailable,
    JointClaimsUnavailable,
}

internal sealed record PlanningEconomyAdmissionResult(
    PlanningEconomyAdmissionFailure Failure,
    ImmutableArray<ProductionCompletionProposal> Production,
    ImmutableArray<TransportJobId> Freight)
{
    internal bool IsFeasible => Failure == PlanningEconomyAdmissionFailure.None;
}

/// <summary>Joins prepared production and freight submissions at one ordered economy commit boundary.</summary>
internal static class PlanningEconomyAdmission
{
    /// <summary>Publishes every step in the group or leaves all owners and allocators unchanged on rejection.</summary>
    internal static PlanningEconomyAdmissionResult Admit(PlanningProductionPreparation? production,
        IReadOnlyCollection<FactionFreightOption> freight, PlanningFreightAdmissionContext context)
    {
        FactionFreightOption[] ordered = freight.OrderBy(option => option.ShipId.Value)
            .ThenBy(option => option.OfferId.Value).ToArray();
        PlanningEconomyAdmissionFailure failure = Check(production, ordered, context);
        if (failure != PlanningEconomyAdmissionFailure.None)
            return new(failure, [], []);

        // Both owners have preflighted the combined claims. Consume production inputs first
        // so freight's subsequent stock calculation sees the same residual quantities.
        ImmutableArray<ProductionCompletionProposal> completed = production?.Prepared?.Commit() ?? [];
        var jobs = ImmutableArray.CreateBuilder<TransportJobId>(ordered.Length);
        foreach (FactionFreightOption option in ordered)
        {
            jobs.Add(context.Board.CommitFactionFreight(option, context.TransportIds, context.ReservationIds,
                context.Ships.GetFreighter(option.ShipId)!, context.Inventories, context.Now));
        }

        return new(PlanningEconomyAdmissionFailure.None, completed, jobs.MoveToImmutable());
    }

    /// <summary>Checks both owners' prospective changes without publishing any order or allocator effect.</summary>
    internal static PlanningEconomyAdmissionFailure Check(PlanningProductionPreparation? production,
        FactionFreightOption[] freight, PlanningFreightAdmissionContext context)
    {
        if (production is not null && (production.Prepared is not { } planned
            || !planned.IsCurrent(context.Inventories, context.ReservationIds, context.Now)))
        {
            return PlanningEconomyAdmissionFailure.ProductionUnavailable;
        }

        ImmutableArray<PlanningStockDraw> productionDraws = production?.Assessment.StockClaims ?? [];
        if (!LogisticsSystem.CanAdmitFactionFreightGroup(freight, context.Board,
            context.TransportIds, context.ReservationIds, context.Ships, context.Inventories,
            context.Navigation, context.Timing, context.Now, context.CanUseEndpoint, (ulong)productionDraws.Length))
        {
            return PlanningEconomyAdmissionFailure.FreightUnavailable;
        }

        return CanCommitTogether(production?.Prepared, productionDraws, freight, context)
            ? PlanningEconomyAdmissionFailure.None : PlanningEconomyAdmissionFailure.JointClaimsUnavailable;
    }

    /// <summary>Checks limits that can be overcommitted by otherwise valid owner submissions.</summary>
    private static bool CanCommitTogether(PreparedPlanningProduction? production,
        ImmutableArray<PlanningStockDraw> productionDraws, FactionFreightOption[] freight,
        PlanningFreightAdmissionContext context)
    {
        PlanningStockDraw[] draws = productionDraws.Concat(freight.Select(option =>
            new PlanningStockDraw(option.SourceInventoryId, option.Request.MaterialId, option.Request.Quantity))).ToArray();
        if (context.Inventories.CheckPlanningDraws(draws) is not null
            || draws.GroupBy(draw => draw.InventoryId).Any(group =>
                !context.Inventories.Get(group.Key)!.CanAdmitPlanningDraws((ulong)group.Count())))
        {
            return false;
        }

        // Logistics has already bounded each destination total by its capacity.
        var intake = freight.GroupBy(option => option.Request.DestinationInventoryId)
            .ToDictionary(group => group.Key, group => group.Aggregate(Quantity.Zero,
                (sum, item) => sum.Add(item.Request.Quantity)));
        return production?.HasOutputStorage(productionDraws, intake) != false;
    }
}
