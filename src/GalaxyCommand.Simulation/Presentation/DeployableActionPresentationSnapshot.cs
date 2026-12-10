using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>One exact sensor item currently available in the acting ship's cargo.</summary>
public sealed record DeployableCargoItemSnapshot(ItemInstanceId ItemId, QualifiedContentKey DefinitionKey);

/// <summary>Current deployable choices for the focused, player-commandable ship.</summary>
public sealed record DeployableActionPresentationSnapshot
{
    /// <summary>Copies the available choices so the presentation retains the values from this capture.</summary>
    public DeployableActionPresentationSnapshot(ShipId shipId, SystemId systemId,
        IEnumerable<DeployableCargoItemSnapshot> availableItems, IEnumerable<EntityId> eligiblePickupTargetIds)
    {
        ShipId = shipId;
        SystemId = systemId;
        AvailableItems = GameSnapshotCollection.Copy(availableItems);
        EligiblePickupTargetIds = GameSnapshotCollection.Copy(eligiblePickupTargetIds);
    }

    public ShipId ShipId { get; }

    public SystemId SystemId { get; }

    public IReadOnlyList<DeployableCargoItemSnapshot> AvailableItems { get; }

    /// <summary>Live same-owner, same-system targets that currently fit in cargo. Admission checks route and state again.</summary>
    public IReadOnlyList<EntityId> EligiblePickupTargetIds { get; }
}
