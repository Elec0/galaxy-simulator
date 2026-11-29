using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>
/// Binds the save wire contract to typed definitions already resolved by the caller.
/// Capture and restoration use separate contexts across processes.
/// </summary>
internal sealed record SaveContentContext(
    AuthoredSaveContent Content,
    IReadOnlyList<ShipDesignPolicyCheckpoint?>? Ships,
    IReadOnlyList<SensorDeployableDefinitionCheckpoint?>? Sensors,
    CargoDispositionPolicyCheckpoint? CargoPolicy,
    IReadOnlyList<RelationshipPrincipalCheckpoint?> Principals,
    RelationshipStandingPolicyCheckpoint? StandingPolicy,
    StationDefinitionCatalog? Stations,
    MaterialInventoryCompatibilityMap? StationMaterials,
    StationStorageLossPolicy? StationLossPolicy)
{
    internal SaveContentContext(AuthoredSaveContent content, GameSessionCheckpoint definitions)
        : this(content, definitions.RuntimePolicies.ShipDefinitions, definitions.RuntimePolicies.SensorDeployableDefinitions,
            definitions.RuntimePolicies.CargoPolicy, definitions.Relationships.Principals, definitions.Relationships.StandingPolicy,
            definitions.Stations?.Setup.Definitions, definitions.Stations?.Setup.Materials, definitions.Stations?.Setup.StorageLossPolicy)
    {
    }

    internal SaveContentContext(ResolvedContentSet catalog,
        IReadOnlyDictionary<ConstructionDesignId, QualifiedContentKey> ships,
        IReadOnlyDictionary<PrincipalId, QualifiedContentKey> principals,
        QualifiedContentKey standingPolicy,
        GameSessionCheckpoint definitions)
        : this(new AuthoredSaveContent(catalog, ships, principals, standingPolicy,
            definitions.Stations?.Setup.Materials.Mappings.ToDictionary(item => item.Key, item => item.Value.Key)
                ?? new Dictionary<MaterialId, QualifiedContentKey>(),
            new Dictionary<string, SystemId>()), definitions)
    {
    }

}

/// <summary>
/// Projects only registered authored definition types. Admitted operation inputs,
/// observed history, and selected maneuver execution retain their own contracts.
/// </summary>
internal sealed class SaveContentReferences(SaveContentContext context)
{
    internal sealed record ShipReference(ConstructionDesignId Id, QualifiedContentKey Key, int? ManeuverBehaviorVersion);
    internal sealed record PrincipalReference(PrincipalId Id, QualifiedContentKey Key);
    internal sealed record CargoReference(QualifiedContentKey Key, int GenerationBehaviorVersion,
        int MergeBehaviorVersion, int OrderingBehaviorVersion, int DurationBehaviorVersion);
    internal sealed record StationLossReference(QualifiedContentKey Key, int BehaviorVersion);

    // Cargo receipts all resolve the same configured policy. Reuse it regardless
    // of how many historical operations refer to it.
    private readonly Lazy<CargoDispositionPolicy?> _cargo = new(() => context.CargoPolicy is { } policy
        ? RuntimePolicyManifest.ResolveCargoPolicy(policy).Value : null);

    internal HashSet<QualifiedContentKey> Roots { get; } = [];

    /// <summary>Records only explicit authored references, leaving historical identifiers to their owner contracts.</summary>
    internal void Track(object reference) => Roots.Add(reference switch
    {
        ShipReference ship => ship.Key,
        PrincipalReference principal => principal.Key,
        CargoReference cargo => cargo.Key,
        StationLossReference loss => loss.Key,
        QualifiedContentKey key => key,
        _ => throw new ArgumentException("Unregistered content reference.", nameof(reference)),
    });

    /// <summary>Includes key-only owner state that already has a wire reference contract.</summary>
    internal void TrackOwnerReferences(GameSessionCheckpoint checkpoint)
    {
        Roots.UnionWith(context.Content.Materials.Values);
        if (checkpoint.Stations?.Setup.Materials is { } stationMaterials
            && (stationMaterials.Mappings.Count != context.Content.Materials.Count
                || stationMaterials.Mappings.Any(item => context.Content.Materials.GetValueOrDefault(item.Key) != item.Value.Key)))
            throw new CheckpointJsonException("$.checkpoint.stations.setup.materials",
                "Station material identities disagree with the saved content bindings.");

        if (checkpoint.Dialogue is { } dialogue)
            Roots.UnionWith(dialogue.Definitions.Select(definition => definition.Key));
        foreach (InventoryCheckpoint inventory in checkpoint.Lifecycle.Inventories.Inventories)
        {
            Roots.UnionWith(inventory.FungibleHoldings.Select(item => item.DefinitionKey));
            Roots.UnionWith(inventory.DiscreteItems.Select(item => item.DefinitionKey));
        }

        if (checkpoint.Cargo is { } cargo)
            foreach (CargoDispositionReceipt receipt in cargo.Receipts)
                Roots.UnionWith(receipt.Request.Selected.Select(selection => selection.DefinitionKey));

        if (checkpoint.InventoryCommit is { } inventoryCommit)
            foreach (InventoryCommitReceiptCheckpoint receipt in inventoryCommit.Receipts)
                switch (receipt.Proposal)
                {
                    case InventoryMutationProposalCheckpoint.StoreFungible store:
                        Roots.Add(store.DefinitionKey);
                        break;
                    case InventoryMutationProposalCheckpoint.CreateDiscrete create:
                        Roots.Add(create.DefinitionKey);
                        break;
                    case InventoryMutationProposalCheckpoint.TransferPhysical transfer:
                        Roots.Add(transfer.DefinitionKey);
                        break;
                }
    }

    /// <summary>Maps definition contracts to wire types while leaving dynamic checkpoint values untouched.</summary>
    internal static Type? WireType(Type type)
    {
        if (type == typeof(ShipDesignPolicyCheckpoint)) return typeof(ShipReference);
        if (type == typeof(RelationshipPrincipalCheckpoint)) return typeof(PrincipalReference);
        if (type == typeof(CargoDispositionPolicyCheckpoint)) return typeof(CargoReference);
        if (type == typeof(StationStorageLossPolicy)) return typeof(StationLossReference);
        if (type == typeof(RelationshipStandingPolicyCheckpoint)
            || type == typeof(SensorDeployableDefinitionCheckpoint) || type == typeof(CargoDispositionPolicy)
            || type == typeof(PhysicalDefinition) || type == typeof(StationDefinition)
            || type == typeof(StationModuleDefinition)) return typeof(QualifiedContentKey);
        return null;
    }

    /// <summary>Preserves saved numeric bindings and explicit compiled behavior versions in the reference.</summary>
    internal object Reference(object definition, string path) => definition switch
    {
        ShipDesignPolicyCheckpoint ship => new ShipReference(ship.Id, ShipKey(ship.Id, path),
            ship.ManeuverCapability?.BehaviorVersion),
        RelationshipPrincipalCheckpoint principal => new PrincipalReference(principal.Id, PrincipalKey(principal.Id, path)),
        RelationshipStandingPolicyCheckpoint => context.Content.StandingPolicy,
        SensorDeployableDefinitionCheckpoint sensor => sensor.Key ?? throw Missing(path),
        CargoDispositionPolicyCheckpoint cargo => new CargoReference(cargo.Key ?? throw Missing(path),
            cargo.GenerationBehaviorVersion, cargo.MergeBehaviorVersion, cargo.OrderingBehaviorVersion,
            cargo.DurationBehaviorVersion),
        CargoDispositionPolicy cargo => cargo.Key,
        PhysicalDefinition physical => physical.Key,
        StationDefinition station => station.Key,
        StationModuleDefinition module => module.Key,
        StationStorageLossPolicy loss => new StationLossReference(loss.Key, loss.BehaviorVersion),
        _ => throw Missing(path),
    };

    /// <summary>Rehydrates registered references from explicit typed bindings before owner construction.</summary>
    internal object Resolve(Type type, object reference, string path)
    {
        if (reference is ShipReference ship)
        {
            if (ship.Key != ShipKey(ship.Id, path)) throw Missing(path + ".key");
            ShipDesignPolicyCheckpoint definition = context.Ships?.SingleOrDefault(item => item?.Id == ship.Id)
                ?? throw Missing(path);
            if (ship.ManeuverBehaviorVersion != definition.ManeuverCapability?.BehaviorVersion)
                throw Missing(path + ".maneuverBehaviorVersion");
            return definition;
        }

        if (reference is PrincipalReference principal)
        {
            if (principal.Key != PrincipalKey(principal.Id, path)) throw Missing(path + ".key");
            return context.Principals.SingleOrDefault(item => item?.Id == principal.Id)
                ?? throw Missing(path);
        }

        if (reference is CargoReference cargo)
        {
            if (context.CargoPolicy is not { } policy || Reference(policy, path) is not CargoReference saved || saved != cargo)
                throw Missing(path);
            return policy;
        }

        if (reference is StationLossReference loss)
        {
            if (context.StationLossPolicy is not { } policy || policy.Key != loss.Key || policy.BehaviorVersion != loss.BehaviorVersion)
                throw Missing(path);
            return policy;
        }

        QualifiedContentKey key = (QualifiedContentKey)reference;
        object? resolved = null;
        if (type == typeof(RelationshipStandingPolicyCheckpoint) && key == context.Content.StandingPolicy)
            resolved = context.StandingPolicy;
        else if (type == typeof(SensorDeployableDefinitionCheckpoint))
            resolved = context.Sensors?.SingleOrDefault(item => item?.Key == key);
        else if (type == typeof(CargoDispositionPolicy) && context.CargoPolicy?.Key == key)
            resolved = _cargo.Value;
        else if (type == typeof(StationDefinition))
            resolved = context.Stations?.Stations.SingleOrDefault(item => item.Key == key);
        else if (type == typeof(StationModuleDefinition))
            resolved = context.Stations?.Modules.SingleOrDefault(item => item.Key == key);
        else if (type == typeof(PhysicalDefinition) && context.StationMaterials?.GetMaterialId(key) is { } material)
            resolved = context.StationMaterials.Get(material);

        return resolved ?? throw Missing(path);
    }

    private QualifiedContentKey ShipKey(ConstructionDesignId id, string path) =>
        context.Content.Ships.GetValueOrDefault(id) ?? throw Missing(path + ".id");

    private QualifiedContentKey PrincipalKey(PrincipalId id, string path) =>
        context.Content.Principals.GetValueOrDefault(id) ?? throw Missing(path + ".id");

    private static CheckpointJsonException Missing(string path) =>
        new(path, "The authored definition or its saved identity binding does not match the supplied content context.");
}
