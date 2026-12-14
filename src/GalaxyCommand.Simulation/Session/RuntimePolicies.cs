using System.Collections.ObjectModel;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

internal sealed record ResolvedRuntimePolicies(
    ISpatialNavigationPlanner Navigation,
    IReadOnlyList<ShipMaterializationPolicy> MaterializationPolicies,
    int FactRetentionCapacity,
    IReadOnlyList<ShipDesign> ShipDefinitions,
    IReadOnlyList<SensorDeployableDefinition> SensorDeployableDefinitions,
    CargoDispositionPolicy? CargoPolicy = null);

/// <summary>
/// Stable capture and resolution boundary for injected behavior that can alter
/// future authoritative results after load.
/// </summary>
internal static class RuntimePolicyManifest
{
    private const string DirectLocalKind = "direct-local";
    private const string HierarchicalKind = "hierarchical";
    private const string ChebyshevTravelTimeKind = "chebyshev-map-distance";
    private const int CurrentBehaviorVersion = 1;
    private const string Path = "$.checkpoint.runtimePolicies";

    /// <summary>
    /// Captures only registered policy implementations and exact configuration;
    /// arbitrary interface implementations are explicitly unsupported for saves.
    /// </summary>
    internal static CheckpointResult<RuntimePolicyManifestCheckpoint> Capture(
        WorldTopology topology,
        ISpatialNavigationPlanner navigation,
        IEnumerable<ShipMaterializationPolicy> materializationPolicies,
        int factRetentionCapacity,
        IEnumerable<ShipDesign>? shipDefinitions = null,
        IEnumerable<SensorDeployableDefinition>? sensorDeployableDefinitions = null,
        CargoDispositionPolicy? cargoPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(materializationPolicies);
        if (factRetentionCapacity <= 0)
        {
            return RejectedManifest(
                $"{Path}.factRetentionCapacity",
                "Fact retention capacity must be positive.");
        }

        string navigationKind;
        ILocalTravelTimeEstimator travelTime;
        switch (navigation)
        {
            case DirectLocalNavigationPlanner direct:
                navigationKind = DirectLocalKind;
                travelTime = direct.TravelTime;
                break;
            case HierarchicalNavigationPlanner hierarchical:
                if (!ReferenceEquals(hierarchical.Topology, topology.Connectors))
                {
                    return RejectedManifest(
                        $"{Path}.navigation.topology",
                        "The hierarchical planner is not bound to the authoritative topology.");
                }

                navigationKind = HierarchicalKind;
                travelTime = hierarchical.TravelTime;
                break;
            default:
                return RejectedManifest(
                    $"{Path}.navigation",
                    "The navigation implementation is not registered for save compatibility.");
        }

        if (travelTime is not ChebyshevLocalTravelTimeEstimator chebyshev)
        {
            return RejectedManifest(
                $"{Path}.travelTime",
                "The travel-time implementation is not registered for save compatibility.");
        }

        ShipMaterializationPolicy[] sourcePolicies = materializationPolicies.ToArray();
        ShipDefinitionCatalog retained;
        try
        {
            retained = new ShipDefinitionCatalog((shipDefinitions ?? [])
                .Concat(sourcePolicies.SelectMany(policy => policy.AllowedDesigns.Values)));
        }
        catch (ArgumentException error)
        {
            return RejectedManifest($"{Path}.shipDefinitions", error.Message);
        }
        MaterializationPolicyCheckpoint[] policies = sourcePolicies
            .OrderBy(policy => policy.FacilityId.Value)
            .Select(CaptureMaterializationPolicy)
            .ToArray();
        return CheckpointResult<RuntimePolicyManifestCheckpoint>.Success(
            new RuntimePolicyManifestCheckpoint(
                new NavigationPolicyCheckpoint(
                    navigationKind,
                    CurrentBehaviorVersion),
                new TravelTimePolicyCheckpoint(
                    ChebyshevTravelTimeKind,
                    CurrentBehaviorVersion,
                    chebyshev.MillisecondsPerMapUnit),
                new ReadOnlyCollection<MaterializationPolicyCheckpoint?>(policies),
                factRetentionCapacity,
                Array.AsReadOnly(retained.Definitions.Select(CaptureShipDesign).ToArray()),
                Array.AsReadOnly((sensorDeployableDefinitions ?? []).OrderBy(definition => definition.Key.ToString(), StringComparer.Ordinal)
                    .Select(definition => new SensorDeployableDefinitionCheckpoint(definition.Key, definition.Name,
                        definition.Physical.CapacityCost, definition.DeploymentRangeUnits, definition.SensorRadiusUnits)).ToArray()),
                cargoPolicy is null ? null : CaptureCargoPolicy(cargoPolicy)));
    }

    /// <summary>
    /// Resolves only exact registered kind and version pairs, validates all
    /// materialization references, and returns isolated runtime policies.
    /// </summary>
    internal static CheckpointResult<ResolvedRuntimePolicies> Resolve(
        RuntimePolicyManifestCheckpoint checkpoint,
        WorldTopology topology,
        IEnumerable<PrincipalId> registeredPrincipals)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(registeredPrincipals);
        if (checkpoint.FactRetentionCapacity <= 0)
        {
            return RejectedResolved(
                $"{Path}.factRetentionCapacity",
                "Fact retention capacity must be positive.");
        }

        CheckpointResult<ILocalTravelTimeEstimator> travelResult =
            ResolveTravelTime(checkpoint.TravelTime);
        if (!travelResult.IsSuccess)
        {
            return CheckpointResult<ResolvedRuntimePolicies>.Rejected(travelResult.Failure!);
        }

        CheckpointResult<ISpatialNavigationPlanner> navigationResult = ResolveNavigation(
            checkpoint.Navigation,
            topology,
            travelResult.Value!);
        if (!navigationResult.IsSuccess)
        {
            return CheckpointResult<ResolvedRuntimePolicies>.Rejected(
                navigationResult.Failure!);
        }

        HashSet<SystemId> systems = topology.Systems.Select(system => system.Id).ToHashSet();
        HashSet<PrincipalId> principals = registeredPrincipals.ToHashSet();
        CheckpointResult<IReadOnlyList<ShipDesign>> definitions = ResolveDesigns(checkpoint.ShipDefinitions);
        if (!definitions.IsSuccess) return CheckpointResult<ResolvedRuntimePolicies>.Rejected(definitions.Failure!);
        CheckpointResult<IReadOnlyList<SensorDeployableDefinition>> sensors = ResolveSensorDeployableDefinitions(checkpoint.SensorDeployableDefinitions);
        if (!sensors.IsSuccess) return CheckpointResult<ResolvedRuntimePolicies>.Rejected(sensors.Failure!);
        CargoDispositionPolicy? cargoPolicy = null;
        if (checkpoint.CargoPolicy is { } savedCargoPolicy)
        {
            CheckpointResult<CargoDispositionPolicy> cargo = ResolveCargoPolicy(savedCargoPolicy);
            if (!cargo.IsSuccess) return CheckpointResult<ResolvedRuntimePolicies>.Rejected(cargo.Failure!);
            cargoPolicy = cargo.Value!;
        }
        CheckpointResult<IReadOnlyList<ShipMaterializationPolicy>> materializationResult =
            ResolveMaterializationPolicies(checkpoint, systems, principals, definitions.Value!);
        if (!materializationResult.IsSuccess)
        {
            return CheckpointResult<ResolvedRuntimePolicies>.Rejected(
                materializationResult.Failure!);
        }

        return CheckpointResult<ResolvedRuntimePolicies>.Success(
            new ResolvedRuntimePolicies(
                navigationResult.Value!,
                materializationResult.Value!,
                checkpoint.FactRetentionCapacity,
                definitions.Value!, sensors.Value!, cargoPolicy));
    }

    /// <summary>Retains exact selected cargo meaning, including unreduced rational cause fractions.</summary>
    internal static CargoDispositionPolicyCheckpoint CaptureCargoPolicy(CargoDispositionPolicy policy) => new(
        policy.Key, policy.GenerationBehaviorVersion, policy.MergeBehaviorVersion,
        policy.OrderingBehaviorVersion, policy.DurationBehaviorVersion,
        Array.AsReadOnly(policy.RecoveryByCause.OrderBy(pair => pair.Key)
            .Select(pair => new CargoRecoveryFractionCheckpoint(pair.Key, pair.Value.Numerator, pair.Value.Denominator)).ToArray()),
        policy.FungibleObjectCount, policy.ScatterRadiusMeters, policy.Lifetime,
        policy.MinimumCollectionDuration, policy.MaximumCollectionDuration, policy.CollectionStorageCap);

    /// <summary>
    /// Resolves saved cargo behavior before live state restoration. Policy validation
    /// rejects unsupported versions and malformed parameters rather than applying
    /// current launch defaults to saved objects or timers.
    /// </summary>
    internal static CheckpointResult<CargoDispositionPolicy> ResolveCargoPolicy(CargoDispositionPolicyCheckpoint checkpoint)
    {
        const string policyPath = Path + ".cargoPolicy";
        if (checkpoint.Key is null || checkpoint.RecoveryByCause is null)
            return Rejected<CargoDispositionPolicy>(policyPath, "Cargo policy requires an exact qualified key and cause fractions.");

        var causes = new List<KeyValuePair<CargoLossCause, CargoRecoveryFraction>>();
        try
        {
            foreach (CargoRecoveryFractionCheckpoint? fraction in checkpoint.RecoveryByCause)
            {
                if (fraction is null)
                    return Rejected<CargoDispositionPolicy>(policyPath + ".recoveryByCause", "A cargo recovery fraction is missing.");
                causes.Add(new(fraction.Cause, new CargoRecoveryFraction(fraction.Numerator, fraction.Denominator)));
            }
            return CheckpointResult<CargoDispositionPolicy>.Success(new CargoDispositionPolicy(
                checkpoint.Key, checkpoint.GenerationBehaviorVersion, checkpoint.MergeBehaviorVersion,
                checkpoint.OrderingBehaviorVersion, checkpoint.DurationBehaviorVersion,
                causes, checkpoint.FungibleObjectCount, checkpoint.ScatterRadiusMeters,
                checkpoint.Lifetime, checkpoint.MinimumCollectionDuration, checkpoint.MaximumCollectionDuration,
                checkpoint.CollectionStorageCap));
        }
        catch (ArgumentException error)
        {
            return Rejected<CargoDispositionPolicy>(policyPath, error.Message);
        }
    }

    private static MaterializationPolicyCheckpoint CaptureMaterializationPolicy(
        ShipMaterializationPolicy policy) =>
        new(
            policy.FacilityId,
            policy.PrincipalId,
            policy.Position.SystemId,
            policy.Position.Position.X,
            policy.Position.Position.Y,
            policy.BaseController.Kind,
            policy.BaseController.Id.Value,
            policy.InitialOrderPolicy,
            Array.AsReadOnly(policy.AllowedDesigns.Keys.OrderBy(id => id.Value).ToArray()));

    /// <summary>Captures operational capabilities independently of producers, preserving the legacy shape for ships without autonomous cargo collection.</summary>
    internal static ShipDesignPolicyCheckpoint CaptureShipDesign(ShipDesign design) => new(
        design.Id,
        design.Name,
        new ReadOnlyCollection<ConstructionInputPolicyCheckpoint?>(
            design.Recipe.Inputs.Select(input =>
                new ConstructionInputPolicyCheckpoint(
                    input.Key,
                    input.Value)).ToArray()),
        design.Recipe.RequiredWork,
        design.CargoCapacity,
        new ShipManeuverCapabilityCheckpoint(
            ShipManeuverCapability.CurrentBehaviorVersion,
            design.ManeuverCapability.BaseMassKilograms,
            design.ManeuverCapability.BaseAcceleration,
            design.ManeuverCapability.CustomPassiveDeceleration,
            design.ManeuverCapability.MaximumSubCruiseSpeed,
            design.ManeuverCapability.CruiseSpeed,
            design.ManeuverCapability.TurnRate,
            design.ManeuverCapability.MovingSpoolDuration),
        design.SensorRadiusUnits,
        design.PickupRangeUnits,
        design.StationConstructionCapability is { } construction
            ? new StationConstructionCapabilityCheckpoint(construction.RangeUnits, construction.Throughput.UnitsPerSecond)
            : null)
    {
        AutonomousCargoCollection = design.AutonomousCargoCollection ? true : null,
    };

    /// <summary>
    /// Resolves the closed travel-time vocabulary without using runtime type names.
    /// </summary>
    private static CheckpointResult<ILocalTravelTimeEstimator> ResolveTravelTime(
        TravelTimePolicyCheckpoint? checkpoint)
    {
        if (checkpoint is null || checkpoint.Kind != ChebyshevTravelTimeKind)
        {
            return RejectedTravel(
                $"{Path}.travelTime.kind",
                "The travel-time policy kind is unavailable.");
        }

        if (checkpoint.BehaviorVersion != CurrentBehaviorVersion)
        {
            return RejectedTravel(
                $"{Path}.travelTime.behaviorVersion",
                "The travel-time behavior version is unavailable.");
        }

        if (checkpoint.MillisecondsPerMapUnit == 0)
        {
            return RejectedTravel(
                $"{Path}.travelTime.millisecondsPerMapUnit",
                "Milliseconds per map unit must be positive.");
        }

        return CheckpointResult<ILocalTravelTimeEstimator>.Success(
            new ChebyshevLocalTravelTimeEstimator(checkpoint.MillisecondsPerMapUnit));
    }

    /// <summary>
    /// Binds a registered planner implementation to the restored authoritative topology.
    /// </summary>
    private static CheckpointResult<ISpatialNavigationPlanner> ResolveNavigation(
        NavigationPolicyCheckpoint? checkpoint,
        WorldTopology topology,
        ILocalTravelTimeEstimator travelTime)
    {
        if (checkpoint is null
            || checkpoint.Kind is not (DirectLocalKind or HierarchicalKind))
        {
            return RejectedNavigation(
                $"{Path}.navigation.kind",
                "The navigation policy kind is unavailable.");
        }

        if (checkpoint.BehaviorVersion != CurrentBehaviorVersion)
        {
            return RejectedNavigation(
                $"{Path}.navigation.behaviorVersion",
                "The navigation behavior version is unavailable.");
        }

        ISpatialNavigationPlanner navigation = checkpoint.Kind == DirectLocalKind
            ? new DirectLocalNavigationPlanner(travelTime)
            : new HierarchicalNavigationPlanner(topology.Connectors, travelTime);
        return CheckpointResult<ISpatialNavigationPlanner>.Success(navigation);
    }

    /// <summary>
    /// Reconstructs exact facility policy and design definitions only after all
    /// identities, content values, and cross-owner references validate.
    /// </summary>
    private static CheckpointResult<IReadOnlyList<ShipMaterializationPolicy>>
        ResolveMaterializationPolicies(
            RuntimePolicyManifestCheckpoint checkpoint,
            HashSet<SystemId> systems,
            HashSet<PrincipalId> principals,
            IReadOnlyList<ShipDesign> definitions)
    {
        if (checkpoint.MaterializationPolicies is null)
        {
            return RejectedMaterialization(Path, "Materialization policies are required.");
        }

        var facilityIds = new HashSet<FacilityId>();
        var policies = new List<ShipMaterializationPolicy>();
        for (int index = 0; index < checkpoint.MaterializationPolicies.Count; index++)
        {
            MaterializationPolicyCheckpoint? policy =
                checkpoint.MaterializationPolicies[index];
            string policyPath = $"{Path}.materializationPolicies[{index}]";
            if (policy is null || policy.FacilityId.Value == 0
                || !facilityIds.Add(policy.FacilityId))
            {
                return RejectedMaterialization(
                    $"{policyPath}.facilityId",
                    "The facility identity is missing or duplicated.");
            }

            if (!principals.Contains(policy.PrincipalId))
            {
                return RejectedMaterialization(
                    $"{policyPath}.principalId",
                    "The materialization principal is not registered.");
            }

            if (!systems.Contains(policy.SystemId))
            {
                return RejectedMaterialization(
                    $"{policyPath}.systemId",
                    "The materialization system is not registered.");
            }

            if (!Enum.IsDefined(policy.BaseControllerKind)
                || policy.BaseControllerKind == ActorControllerKind.Script
                || string.IsNullOrWhiteSpace(policy.BaseControllerId)
                || policy.InitialOrderPolicy != InitialShipOrderPolicy.NoInitialOrder)
            {
                return RejectedMaterialization(
                    policyPath,
                    "The controller or initial-order policy is invalid.");
            }

            if (policy.AllowedDesignIds is null || policy.AllowedDesignIds.Count == 0)
                return RejectedMaterialization($"{policyPath}.allowedDesignIds", "A construction policy requires explicit retained design references.");
            var allowed = new List<ShipDesign>();
            var seen = new HashSet<ConstructionDesignId>();
            for (int designIndex = 0; designIndex < policy.AllowedDesignIds.Count; designIndex++)
            {
                ConstructionDesignId id = policy.AllowedDesignIds[designIndex];
                ShipDesign? definition = definitions.FirstOrDefault(candidate => candidate.Id == id);
                if (definition is null || !seen.Add(id))
                    return RejectedMaterialization($"{policyPath}.allowedDesignIds[{designIndex}]",
                        "Allowed designs must uniquely reference retained ship definitions.");
                allowed.Add(definition);
            }

            policies.Add(new ShipMaterializationPolicy(
                policy.FacilityId,
                policy.PrincipalId,
                new SystemPosition(
                    policy.SystemId,
                    new SpatialPosition(policy.X, policy.Y)),
                new ActorController(
                    policy.BaseControllerKind,
                    new CommandSourceId(policy.BaseControllerId)),
                policy.InitialOrderPolicy,
                allowed));
        }

        policies.Sort((left, right) => left.FacilityId.Value.CompareTo(right.FacilityId.Value));
        return CheckpointResult<IReadOnlyList<ShipMaterializationPolicy>>.Success(
            new ReadOnlyCollection<ShipMaterializationPolicy>(policies));
    }

    /// <summary>
    /// Restores complete ship design definitions with unique ordered material inputs.
    /// </summary>
    private static CheckpointResult<IReadOnlyList<ShipDesign>> ResolveDesigns(
        IReadOnlyList<ShipDesignPolicyCheckpoint?>? savedDefinitions)
    {
        if (savedDefinitions is null)
        {
            return RejectedDesigns(
                $"{Path}.shipDefinitions",
                "Independent ship definitions are required.");
        }

        var ids = new HashSet<ConstructionDesignId>();
        var designs = new List<ShipDesign>();
        for (int index = 0; index < savedDefinitions.Count; index++)
        {
            ShipDesignPolicyCheckpoint? design = savedDefinitions[index];
            string designPath = $"{Path}.shipDefinitions[{index}]";
            if (design is null || design.Id.Value == 0 || !ids.Add(design.Id))
            {
                return RejectedDesigns(
                    $"{designPath}.id",
                    "The ship design identity is missing or duplicated.");
            }

            if (design.ManeuverCapability is not null
                && design.ManeuverCapability.BehaviorVersion
                    != ShipManeuverCapability.CurrentBehaviorVersion)
            {
                return RejectedDesigns(
                    $"{designPath}.maneuverCapability.behaviorVersion",
                    "The maneuver behavior version is unavailable.");
            }

            if (design.SensorRadiusUnits is null || design.PickupRangeUnits is null
                || string.IsNullOrWhiteSpace(design.Name)
                || design.Inputs is null
                || !TryResolveManeuverCapability(
                    design.ManeuverCapability,
                    out ShipManeuverCapability? maneuverCapability))
            {
                return RejectedDesigns(designPath, "The ship design definition is incomplete.");
            }

            StationConstructionCapability? construction = null;
            if (design.StationConstructionCapability is { } savedConstruction)
            {
                // Null means no capability. A present zero-throughput capability
                // is malformed authority, not another spelling of absence.
                if (savedConstruction.ThroughputUnitsPerSecond == 0)
                    return RejectedDesigns($"{designPath}.stationConstructionCapability.throughputUnitsPerSecond",
                        "Station construction throughput must be positive.");
                construction = new StationConstructionCapability(savedConstruction.RangeUnits,
                    new Throughput(savedConstruction.ThroughputUnitsPerSecond));
            }

            var inputs = new SortedDictionary<MaterialId, Quantity>(
                EntityIdComparer<MaterialId>.Instance);
            for (int inputIndex = 0; inputIndex < design.Inputs.Count; inputIndex++)
            {
                ConstructionInputPolicyCheckpoint? input = design.Inputs[inputIndex];
                if (input is null || input.MaterialId.Value == 0
                    || !inputs.TryAdd(input.MaterialId, input.Quantity))
                {
                    return RejectedDesigns(
                        $"{designPath}.inputs[{inputIndex}].materialId",
                        "The material input identity is missing or duplicated.");
                }
            }

            designs.Add(new ShipDesign(
                design.Id,
                design.Name,
                new ConstructionRecipe(inputs, design.RequiredWork),
                design.CargoCapacity,
                maneuverCapability!,
                design.SensorRadiusUnits!.Value,
                design.PickupRangeUnits!.Value,
                autonomousCargoCollection: design.AutonomousCargoCollection == true,
                stationConstructionCapability: construction));
        }

        designs.Sort((left, right) => left.Id.Value.CompareTo(right.Id.Value));
        return CheckpointResult<IReadOnlyList<ShipDesign>>.Success(
            new ReadOnlyCollection<ShipDesign>(designs));
    }

    /// <summary>Restores explicit sensor definition values before any inventory or deployable owner is published.</summary>
    private static CheckpointResult<IReadOnlyList<SensorDeployableDefinition>> ResolveSensorDeployableDefinitions(
        IReadOnlyList<SensorDeployableDefinitionCheckpoint?>? savedDefinitions)
    {
        if (savedDefinitions is null)
            return Rejected<IReadOnlyList<SensorDeployableDefinition>>($"{Path}.sensorDeployableDefinitions", "Sensor definition collection is required.");
        var keys = new HashSet<QualifiedContentKey>();
        var definitions = new List<SensorDeployableDefinition>();
        foreach (SensorDeployableDefinitionCheckpoint? saved in savedDefinitions)
        {
            if (saved?.Key is null || saved.Key.ContentKind.Value != "sensor-deployable"
                || string.IsNullOrWhiteSpace(saved.Name) || saved.CapacityCost == Quantity.Zero || !keys.Add(saved.Key))
                return Rejected<IReadOnlyList<SensorDeployableDefinition>>($"{Path}.sensorDeployableDefinitions", "A sensor definition is incomplete or duplicated.");
            definitions.Add(new SensorDeployableDefinition(saved.Key, saved.Name, saved.CapacityCost,
                saved.DeploymentRangeUnits, saved.SensorRadiusUnits));
        }
        return CheckpointResult<IReadOnlyList<SensorDeployableDefinition>>.Success(Array.AsReadOnly(definitions.ToArray()));
    }

    /// <summary>
    /// Reconstructs maneuver capability only when every fixed-point magnitude
    /// and authored whole-unit value remains positive.
    /// </summary>
    private static bool TryResolveManeuverCapability(
        ShipManeuverCapabilityCheckpoint? checkpoint,
        out ShipManeuverCapability? capability)
    {
        if (checkpoint is null
            || checkpoint.BaseMassKilograms == 0
            || checkpoint.BaseAcceleration.MillimetersPerSecondSquared == 0
            || checkpoint.CustomPassiveDeceleration is ManeuverAcceleration custom
                && custom.MillimetersPerSecondSquared == 0
            || checkpoint.MaximumSubCruiseSpeed.MillimetersPerSecond == 0
            || checkpoint.CruiseSpeed.MillimetersPerSecond == 0
            || checkpoint.TurnRate.MillidegreesPerSecond == 0
            || checkpoint.MovingSpoolDuration == SimulationDuration.Zero)
        {
            capability = null;
            return false;
        }

        capability = new ShipManeuverCapability(
            checkpoint.BaseMassKilograms,
            checkpoint.BaseAcceleration,
            checkpoint.CustomPassiveDeceleration,
            checkpoint.MaximumSubCruiseSpeed,
            checkpoint.CruiseSpeed,
            checkpoint.TurnRate,
            checkpoint.MovingSpoolDuration);
        return true;
    }

    private static CheckpointResult<T> Rejected<T>(string path, string message)
        where T : class =>
        CheckpointResult<T>.Rejected(new CheckpointValidationFailure(path, message));

    private static CheckpointResult<RuntimePolicyManifestCheckpoint> RejectedManifest(
        string path,
        string message) => Rejected<RuntimePolicyManifestCheckpoint>(path, message);

    private static CheckpointResult<ResolvedRuntimePolicies> RejectedResolved(
        string path,
        string message) => Rejected<ResolvedRuntimePolicies>(path, message);

    private static CheckpointResult<ILocalTravelTimeEstimator> RejectedTravel(
        string path,
        string message) => Rejected<ILocalTravelTimeEstimator>(path, message);

    private static CheckpointResult<ISpatialNavigationPlanner> RejectedNavigation(
        string path,
        string message) => Rejected<ISpatialNavigationPlanner>(path, message);

    private static CheckpointResult<IReadOnlyList<ShipMaterializationPolicy>>
        RejectedMaterialization(string path, string message) =>
        Rejected<IReadOnlyList<ShipMaterializationPolicy>>(path, message);

    private static CheckpointResult<IReadOnlyList<ShipDesign>> RejectedDesigns(
        string path,
        string message) => Rejected<IReadOnlyList<ShipDesign>>(path, message);
}
