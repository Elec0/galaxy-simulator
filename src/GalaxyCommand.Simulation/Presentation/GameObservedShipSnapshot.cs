using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>
/// A current detected ship with disclosed identity and kinematics.
/// Only owned assets carry detailed orders, control, and future motion.
/// </summary>
public sealed record GameObservedShipSnapshot(
    EntityId EntityId,
    ShipId Id,
    PrincipalId PrincipalId,
    ConstructionDesignId DesignId,
    SystemPosition? Position,
    ShipVelocity Velocity,
    ShipHeading Heading,
    GameShipSnapshot? OwnedDetail)
{
    /// <summary>The authored key for the observed design, when the session has a content binding.</summary>
    public QualifiedContentKey? DefinitionKey { get; init; }
}
