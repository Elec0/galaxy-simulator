using System.Collections.ObjectModel;
using GalaxyCommand.Content;

using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

internal sealed record EconomyFacilityCheckpoint(
    FacilityId FacilityId,
    InventoryId InventoryId,
    LocationId LocationId,
    SystemPosition Position,
    MaterialId? ProductionOutput,
    StationFacilityBinding? StationBinding = null, QualifiedContentKey? StationModuleDefinitionKey = null)
{
    internal Recipe? PlanningRecipe { get; init; }
}

internal sealed record SessionEconomyCheckpoint(
    IReadOnlyList<EconomyFacilityCheckpoint?> Facilities,
    ProductionOwnerCheckpoint Production,
    ConstructionOwnerCheckpoint Construction,
    TransportOwnerCheckpoint Transport,
    IReadOnlyList<RetiredEconomyFacilityCheckpoint?>? RetiredFacilities = null,
    IdSequenceCheckpoint? FacilityIds = null,
    IdSequenceCheckpoint? LocationIds = null)
{
    internal EventKey? PendingWake { get; init; }

    internal FactionPlanningCheckpoint? Planning { get; init; }

    internal EventKey? PendingPlanningWake { get; init; }
}

internal sealed record RetiredEconomyFacilityCheckpoint(
    EconomyFacilityCheckpoint Facility,
    ProductionLineCheckpoint? Production,
    ConstructionProcessCheckpoint? Construction);

