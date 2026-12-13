using System.Collections.ObjectModel;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

internal sealed record StaticScenarioIdentity(PackageId PackageId, LocalContentId ScenarioId);

/// <summary>Retains the exact identities assigned when the authored session was composed.</summary>
internal sealed record AuthoredSaveContent(
    ResolvedContentSet Catalog,
    IReadOnlyDictionary<ConstructionDesignId, QualifiedContentKey> Ships,
    IReadOnlyDictionary<PrincipalId, QualifiedContentKey> Principals,
    QualifiedContentKey StandingPolicy,
    IReadOnlyDictionary<MaterialId, QualifiedContentKey> Materials,
    IReadOnlyDictionary<string, SystemId> Systems)
{
    internal StaticScenarioIdentity? ScenarioIdentity { get; init; }
}

/// <summary>
/// Initial authoritative spatial state for one ship. Runtime spawning remains
/// outside this setup-only contract.
/// </summary>
public sealed record InitialShipSetup
{
    /// <summary>
    /// Creates validated initial state and optional discrete cargo for one principal-owned ship.
    /// Cargo is copied in definition order and rejected if its checked capacity exceeds the hull.
    /// </summary>
    public InitialShipSetup(
        EntityId entityId,
        ShipId id,
        InventoryId cargoInventoryId,
        PrincipalId principalId,
        ShipDesign design,
        SystemPosition position,
        ActorController baseController,
        ShipHeading? heading = null,
        IEnumerable<PhysicalDefinition>? cargo = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(entityId.Value);
        ArgumentOutOfRangeException.ThrowIfZero(id.Value);
        ArgumentOutOfRangeException.ThrowIfZero(cargoInventoryId.Value);
        ArgumentOutOfRangeException.ThrowIfZero(principalId.Value);
        ArgumentNullException.ThrowIfNull(design);
        ArgumentOutOfRangeException.ThrowIfZero(position.SystemId.Value);
        ArgumentNullException.ThrowIfNull(baseController);
        if (baseController.Kind == ActorControllerKind.Script)
        {
            throw new ArgumentException(
                "A script cannot be an actor's persistent base controller.",
                nameof(baseController));
        }

        EntityId = entityId;
        Id = id;
        CargoInventoryId = cargoInventoryId;
        PrincipalId = principalId;
        Design = design;
        Position = position;
        BaseController = baseController;
        Heading = heading ?? ShipHeading.Zero;
        PhysicalDefinition[] cargoValues = (cargo ?? []).ToArray();
        foreach (PhysicalDefinition definition in cargoValues)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (definition.HoldingKind != PhysicalHoldingKind.Discrete)
                throw new ArgumentException("Initial discrete cargo requires discrete definitions.", nameof(cargo));
        }
        ulong used = 0;
        foreach (PhysicalDefinition definition in cargoValues)
            used = checked(used + definition.CapacityCost.Units);
        if (used > design.CargoCapacity.Units)
            throw new ArgumentException("Initial cargo exceeds the ship's capacity.", nameof(cargo));
        Cargo = Array.AsReadOnly(cargoValues.OrderBy(definition => definition.Key.ToString(), StringComparer.Ordinal).ToArray());
    }

    public EntityId EntityId { get; }

    public ShipId Id { get; }

    public InventoryId CargoInventoryId { get; }

    public PrincipalId PrincipalId { get; }

    public ShipDesign Design { get; }

    public SystemPosition Position { get; }

    public ActorController BaseController { get; }

    public ShipHeading Heading { get; }

    /// <summary>Gets one explicit definition per initially stored discrete item, in canonical order.</summary>
    public IReadOnlyList<PhysicalDefinition> Cargo { get; }
}

/// <summary>
/// Explicit immutable input used to construct a clean game session.
/// Relationships supply its registered player observer; every constructor
/// requires that player's explicit local command source independently of actor
/// control. Runtime source inference and hidden sensor defaults are not used.
/// </summary>
public sealed class GameSessionSetup
{
    /// <summary>
    /// Creates setup with a resolved random seed and without connector
    /// topology or materialization policies.
    /// </summary>
    public GameSessionSetup(
        IEnumerable<StarSystem> systems,
        IEnumerable<InitialShipSetup> ships,
        RelationshipSetup relationships,
        RandomRootSeed randomRootSeed,
        int factRetentionCapacity,
        CommandSource playerCommandSource)
        : this(
            systems,
            ships,
            new ConnectorTopology(
                Array.Empty<ConnectorEndpoint>(),
                Array.Empty<TransitConnection>()),
            Array.Empty<ShipMaterializationPolicy>(),
            null,
            relationships,
            randomRootSeed,
            factRetentionCapacity,
            playerCommandSource)
    {
    }

    /// <summary>
    /// Creates setup with a resolved random seed, connector topology, and no
    /// materialization policies.
    /// </summary>
    public GameSessionSetup(
        IEnumerable<StarSystem> systems,
        IEnumerable<InitialShipSetup> ships,
        ConnectorTopology connectorTopology,
        RelationshipSetup relationships,
        RandomRootSeed randomRootSeed,
        int factRetentionCapacity,
        CommandSource playerCommandSource)
        : this(
            systems,
            ships,
            connectorTopology,
            Array.Empty<ShipMaterializationPolicy>(),
            null,
            relationships,
            randomRootSeed,
            factRetentionCapacity,
            playerCommandSource)
    {
    }

    /// <summary>
    /// Validates and canonicalizes the complete initial clean-session state,
    /// including its required resolved random seed.
    /// </summary>
    public GameSessionSetup(
        IEnumerable<StarSystem> systems,
        IEnumerable<InitialShipSetup> ships,
        ConnectorTopology connectorTopology,
        IEnumerable<ShipMaterializationPolicy> materializationPolicies,
        RelationshipSetup relationships,
        RandomRootSeed randomRootSeed,
        int factRetentionCapacity,
        CommandSource playerCommandSource)
        : this(
            systems,
            ships,
            connectorTopology,
            materializationPolicies,
            null,
            relationships,
            randomRootSeed,
            factRetentionCapacity,
            playerCommandSource)
    {
    }

    /// <summary>
    /// Validates and canonicalizes complete initial state, including optional
    /// session-owned economic configuration, explicit deployable definitions,
    /// and the required resolved random seed. Duplicate definition keys reject setup.
    /// </summary>
    public GameSessionSetup(
        IEnumerable<StarSystem> systems,
        IEnumerable<InitialShipSetup> ships,
        ConnectorTopology connectorTopology,
        IEnumerable<ShipMaterializationPolicy> materializationPolicies,
        GameSessionEconomySetup? economy,
        RelationshipSetup relationships,
        RandomRootSeed randomRootSeed,
        int factRetentionCapacity,
        CommandSource playerCommandSource,
        IEnumerable<SensorDeployableDefinition>? sensorDeployableDefinitions = null,
        CargoDispositionPolicy? cargoPolicy = null,
        StationRuntimeSetup? stations = null,
        DialogueDefinitionCatalog? dialogueDefinitions = null,
        IEnumerable<InitialStationInventorySetup>? stationInventories = null)
    {
        ArgumentNullException.ThrowIfNull(systems);
        ArgumentNullException.ThrowIfNull(ships);
        ArgumentNullException.ThrowIfNull(connectorTopology);
        ArgumentNullException.ThrowIfNull(materializationPolicies);
        ArgumentNullException.ThrowIfNull(relationships);
        ArgumentNullException.ThrowIfNull(playerCommandSource);
        if (playerCommandSource.Kind != CommandSourceKind.Player)
            throw new ArgumentException("The presentation command source must be a player source.", nameof(playerCommandSource));
        ArgumentNullException.ThrowIfNull(randomRootSeed);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            factRetentionCapacity);

        StarSystem[] systemValues = systems.ToArray();
        InitialShipSetup[] shipValues = ships.ToArray();
        ShipMaterializationPolicy[] policyValues = materializationPolicies.ToArray();
        var principalIds = new HashSet<PrincipalId>(
            relationships.Principals.Select(principal => principal.Id));
        var systemIds = new HashSet<SystemId>();
        foreach (StarSystem system in systemValues)
        {
            ArgumentNullException.ThrowIfNull(system);
            if (!systemIds.Add(system.Id))
            {
                throw new ArgumentException(
                    $"Duplicate system {system.Id}.",
                    nameof(systems));
            }
        }

        var shipIds = new HashSet<ShipId>();
        var entityIds = new HashSet<EntityId>();
        var cargoInventoryIds = new HashSet<InventoryId>();
        foreach (InitialShipSetup ship in shipValues)
        {
            ArgumentNullException.ThrowIfNull(ship);
            if (!shipIds.Add(ship.Id))
            {
                throw new ArgumentException(
                    $"Duplicate ship {ship.Id}.",
                    nameof(ships));
            }

            if (!entityIds.Add(ship.EntityId))
            {
                throw new ArgumentException(
                    $"Duplicate entity {ship.EntityId}.",
                    nameof(ships));
            }

            if (!cargoInventoryIds.Add(ship.CargoInventoryId))
            {
                throw new ArgumentException(
                    $"Duplicate cargo inventory {ship.CargoInventoryId}.",
                    nameof(ships));
            }

            if (!systemIds.Contains(ship.Position.SystemId))
            {
                throw new ArgumentException(
                    $"Ship {ship.Id} references unknown system {ship.Position.SystemId}.",
                    nameof(ships));
            }

            if (!principalIds.Contains(ship.PrincipalId))
            {
                throw new ArgumentException(
                    $"Ship {ship.Id} references unknown principal {ship.PrincipalId}.",
                    nameof(ships));
            }
        }

        foreach (ConnectorEndpoint endpoint in connectorTopology.Endpoints)
        {
            if (!systemIds.Contains(endpoint.Position.SystemId))
            {
                throw new ArgumentException(
                    $"Connector endpoint {endpoint.Id} references unknown system {endpoint.Position.SystemId}.",
                    nameof(connectorTopology));
            }
        }

        var policyFacilityIds = new HashSet<FacilityId>();
        foreach (ShipMaterializationPolicy policy in policyValues)
        {
            ArgumentNullException.ThrowIfNull(policy);
            if (!policyFacilityIds.Add(policy.FacilityId))
            {
                throw new ArgumentException(
                    $"Duplicate materialization policy for facility {policy.FacilityId}.",
                    nameof(materializationPolicies));
            }

            if (!systemIds.Contains(policy.Position.SystemId))
            {
                throw new ArgumentException(
                    $"Materialization policy {policy.FacilityId} references unknown system {policy.Position.SystemId}.",
                    nameof(materializationPolicies));
            }

            if (!principalIds.Contains(policy.PrincipalId))
            {
                throw new ArgumentException(
                    $"Materialization policy {policy.FacilityId} references unknown principal {policy.PrincipalId}.",
                    nameof(materializationPolicies));
            }
        }

        ValidateEconomy(
            economy,
            systemIds,
            shipIds,
            cargoInventoryIds,
            principalIds,
            policyValues);

        Systems = new ReadOnlyCollection<StarSystem>(systemValues);
        Ships = new ReadOnlyCollection<InitialShipSetup>(shipValues);
        ConnectorTopology = connectorTopology;
        MaterializationPolicies =
            new ReadOnlyCollection<ShipMaterializationPolicy>(policyValues);
        Economy = economy;
        Relationships = relationships;
        RandomRootSeed = randomRootSeed;
        FactRetentionCapacity = factRetentionCapacity;
        PlayerCommandSource = playerCommandSource;
        CargoPolicy = cargoPolicy;
        Stations = stations?.BindPlayer(playerCommandSource, relationships.PlayerPrincipalId);
        StationInventories = ValidateStationInventories(stationInventories, Stations, economy,
            principalIds, systemIds, entityIds, cargoInventoryIds);
        DialogueDefinitions = dialogueDefinitions ?? new DialogueDefinitionCatalog([]);
        stations?.Definitions.ValidateForSession(stations.Materials, systemIds);
        if (Stations is not null && Stations.CommandAuthorities.Any(authority => !principalIds.Contains(authority.Principal)))
            throw new ArgumentException("Station command authority references an unknown principal.", nameof(stations));
        SensorDeployableDefinitions = Array.AsReadOnly((sensorDeployableDefinitions ?? [])
            .OrderBy(definition => definition.Key.ToString(), StringComparer.Ordinal).ToArray());
        if (SensorDeployableDefinitions.Select(definition => definition.Key).Distinct().Count()
            != SensorDeployableDefinitions.Count)
            throw new ArgumentException("Deployable definition keys must be unique.", nameof(sensorDeployableDefinitions));
    }

    public IReadOnlyList<StarSystem> Systems { get; }

    public DialogueDefinitionCatalog DialogueDefinitions { get; }

    public IReadOnlyList<InitialShipSetup> Ships { get; }

    public ConnectorTopology ConnectorTopology { get; }

    public IReadOnlyList<ShipMaterializationPolicy> MaterializationPolicies { get; }

    /// <summary>
    /// Gets the optional generic new-game economic seed used to construct the
    /// session's private economy, construction, and transport owners.
    /// </summary>
    public GameSessionEconomySetup? Economy { get; }

    public RelationshipSetup Relationships { get; }

    /// <summary>
    /// Gets the resolved authoritative seed required before session creation.
    /// </summary>
    public RandomRootSeed RandomRootSeed { get; }

    public int FactRetentionCapacity { get; }

    public CommandSource PlayerCommandSource { get; }

    /// <summary>Gets the resolved portable sensor definitions in qualified-key order.</summary>
    public IReadOnlyList<SensorDeployableDefinition> SensorDeployableDefinitions { get; }

    /// <summary>Gets the explicitly selected cargo policy, or null when this session has no cargo domain.</summary>
    public CargoDispositionPolicy? CargoPolicy { get; }

    public StationRuntimeSetup? Stations { get; }

    public IReadOnlyList<InitialStationInventorySetup> StationInventories { get; }

    /// <summary>Gets the bindings needed to save an authored session without looking up keys by display names.</summary>
    internal AuthoredSaveContent? AuthoredSaveContent { get; init; }

    private static ReadOnlyCollection<InitialStationInventorySetup> ValidateStationInventories(
        IEnumerable<InitialStationInventorySetup>? inventories, StationRuntimeSetup? stations,
        GameSessionEconomySetup? economy, HashSet<PrincipalId> principals, HashSet<SystemId> systems,
        HashSet<EntityId> shipEntities, HashSet<InventoryId> shipInventories)
    {
        InitialStationInventorySetup[] values = (inventories ?? []).ToArray();
        var ids = new HashSet<InventoryId>(shipInventories);
        ids.UnionWith(economy?.Inventories.Select(item => item.InventoryId) ?? []);
        var entities = new HashSet<EntityId>(shipEntities);
        foreach (InitialStationInventorySetup seed in values)
        {
            ArgumentNullException.ThrowIfNull(seed);
            InitialStationSetup[] origins = stations?.InitialStations
                .Where(item => item.EntityId == seed.StationEntityId).ToArray() ?? [];
            if (!ids.Add(seed.Id) || !entities.Add(seed.StationEntityId) || origins.Length != 1
                || !principals.Contains(seed.PrincipalId))
                throw new ArgumentException("Station inventory identity or origin is invalid.", nameof(inventories));
            InitialStationSetup origin = origins[0];
            StationDefinition? definition = stations!.Definitions.Stations
                .FirstOrDefault(item => item.Key == origin.DefinitionKey);
            if (origin.InventoryId != seed.Id || origin.PrincipalId != seed.PrincipalId
                || !systems.Contains(origin.Position.SystemId) || origin.CreatedAt != SimulationTime.Zero
                || origin.Modules.Count != 0 || definition is null
                || definition.BaseCapacity != seed.Capacity || !definition.PlacementRules.Allows(origin.Position))
                throw new ArgumentException("Station inventory must match an empty authored base origin.", nameof(inventories));
        }
        return Array.AsReadOnly(values.OrderBy(item => item.Id.Value).ToArray());
    }

    private static void ValidateEconomy(
        GameSessionEconomySetup? economy,
        HashSet<SystemId> systemIds,
        HashSet<ShipId> shipIds,
        HashSet<InventoryId> cargoInventoryIds,
        HashSet<PrincipalId> principalIds,
        IEnumerable<ShipMaterializationPolicy> policies)
    {
        if (economy is null)
        {
            return;
        }

        var facilityIds = new HashSet<FacilityId>();
        var policiesByFacility = policies.ToDictionary(policy => policy.FacilityId);
        foreach (EconomyFacilitySetup facility in economy.Facilities)
        {
            if (!systemIds.Contains(facility.Position.SystemId)
                || cargoInventoryIds.Contains(facility.InventoryId)
                || !facilityIds.Add(facility.FacilityId))
            {
                throw new ArgumentException(
                    $"Economy facility {facility.FacilityId} has an unknown system, conflicts with ship cargo, or is duplicated.",
                    nameof(economy));
            }

            if (economy.MaterialCompatibility is not null
                && (facility.ControllingPrincipalId is not { } principalId
                    || !principalIds.Contains(principalId)
                    || policiesByFacility.TryGetValue(
                        facility.FacilityId,
                        out ShipMaterializationPolicy? policy)
                    && policy.PrincipalId != principalId))
            {
                throw new ArgumentException(
                    $"Economy facility {facility.FacilityId} has an unknown or inconsistent controlling principal.",
                    nameof(economy));
            }
        }

        foreach (InitialFreighterSetup freighter in economy.Freighters)
        {
            if (!shipIds.Contains(freighter.ShipId))
            {
                throw new ArgumentException(
                    $"Economy freighter {freighter.ShipId} is not a session ship.",
                    nameof(economy));
            }
        }

        if (economy.InitialPlanningRequests.Any(request => !principalIds.Contains(request.Faction))
            || economy.PlanningGoals.Any(goal => !principalIds.Contains(goal.Key.Faction))
            || economy.FactionGovernments.Any(government => !principalIds.Contains(government.Faction))
            || economy.PlanningDelegations.Any(delegation => !principalIds.Contains(delegation.Faction)
                || !shipIds.Contains(delegation.Ship)))
            throw new ArgumentException("Planning setup refers to an unknown faction or delegated ship.", nameof(economy));

        foreach (InitialConstructionOrderSetup order in economy.ConstructionOrders)
        {
            if (!policiesByFacility.TryGetValue(order.FacilityId, out ShipMaterializationPolicy? policy)
                || policy.GetDesign(order.DesignId) is null)
            {
                throw new ArgumentException(
                    $"Construction order {order.DesignId} has no matching materialization policy at facility {order.FacilityId}.",
                    nameof(economy));
            }
        }
    }
}
