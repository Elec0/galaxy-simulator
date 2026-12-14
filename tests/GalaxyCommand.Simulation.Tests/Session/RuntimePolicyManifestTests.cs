using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class RuntimePolicyManifestTests
{
    private static readonly PrincipalId Principal = new(1);

    [Fact]
    public void RestoreRejectsMissingIndependentDefinitionsInsteadOfInferringFromAProducer()
    {
        RuntimePolicyManifestCheckpoint invalid = Manifest() with { ShipDefinitions = null };
        Assert.False(RuntimePolicyManifest.Resolve(invalid, Topology(), [Principal]).IsSuccess);
    }

    [Fact]
    public void ConstructionPolicyMustReferenceAnExistingIndependentDefinition()
    {
        RuntimePolicyManifestCheckpoint checkpoint = Manifest();
        MaterializationPolicyCheckpoint policy = checkpoint.MaterializationPolicies[0]!;
        RuntimePolicyManifestCheckpoint invalid = Copy(checkpoint,
            policy with { AllowedDesignIds = [new ConstructionDesignId(99)] });
        Assert.False(RuntimePolicyManifest.Resolve(invalid, Topology(), [Principal]).IsSuccess);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureRejectsConflictingMeaningsForOneRetainedDesignId(bool changeCargoPolicy)
    {
        ShipDesign original = GameSessionTestFixture.Design;
        var conflicting = new ShipDesign(original.Id, original.Name, original.Recipe,
            original.CargoCapacity, original.ManeuverCapability,
            changeCargoPolicy ? original.SensorRadiusUnits : original.SensorRadiusUnits + 1, original.PickupRangeUnits,
            autonomousCargoCollection: changeCargoPolicy);
        CheckpointResult<RuntimePolicyManifestCheckpoint> result = RuntimePolicyManifest.Capture(Topology(),
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1)), [], 64,
            [original, conflicting]);
        Assert.False(result.IsSuccess);
        Assert.Equal("$.checkpoint.runtimePolicies.shipDefinitions", result.Failure!.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CargoCollectionOptInSurvivesManifestEncodingAndLegacyOmission(bool enabled)
    {
        ShipDesign original = GameSessionTestFixture.Design;
        var ship = new ShipDesign(original.Id, original.Name, original.Recipe,
            original.CargoCapacity, original.ManeuverCapability, original.SensorRadiusUnits, original.PickupRangeUnits,
            autonomousCargoCollection: enabled);
        WorldTopology topology = Topology();
        RuntimePolicyManifestCheckpoint manifest = Assert.IsType<RuntimePolicyManifestCheckpoint>(RuntimePolicyManifest.Capture(
            topology, new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1)), [], 64, [ship]).Value);
        var codec = new CheckpointValueCodec();
        CheckpointJsonContracts.Register(codec);

        var json = codec.Encode(manifest);
        Assert.Equal(enabled, json.GetProperty("shipDefinitions")[0].TryGetProperty("autonomousCargoCollection", out _));
        RuntimePolicyManifestCheckpoint decoded = codec.Decode<RuntimePolicyManifestCheckpoint>(json);
        ResolvedRuntimePolicies restored = Assert.IsType<ResolvedRuntimePolicies>(RuntimePolicyManifest.Resolve(decoded, topology, [Principal]).Value);

        Assert.Equal(enabled, Assert.Single(restored.ShipDefinitions).AutonomousCargoCollection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmbeddedProviderShipDesignRestoresCargoCollectionOptIn(bool enabled)
    {
        ShipDesign original = GameSessionTestFixture.Design;
        var ship = new ShipDesign(original.Id, original.Name, original.Recipe,
            original.CargoCapacity, original.ManeuverCapability, original.SensorRadiusUnits, original.PickupRangeUnits,
            autonomousCargoCollection: enabled);
        var codec = new CheckpointValueCodec();
        CheckpointJsonContracts.Register(codec);

        var json = codec.Encode(ship);
        ShipDesign restored = codec.Decode<ShipDesign>(json);

        Assert.Equal(enabled, json.TryGetProperty("autonomousCargoCollection", out _));
        Assert.Equal(enabled, restored.AutonomousCargoCollection);
    }

    [Fact]
    public void RestoreDoesNotInventAMissingSensorRadius()
    {
        RuntimePolicyManifestCheckpoint checkpoint = Manifest();
        RuntimePolicyManifestCheckpoint invalid = checkpoint with
        {
            ShipDefinitions = [checkpoint.ShipDefinitions![0]! with { SensorRadiusUnits = null }],
        };
        CheckpointResult<ResolvedRuntimePolicies> result = RuntimePolicyManifest.Resolve(invalid, Topology(), [Principal]);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
    }

    [Fact]
    public void CaptureAndResolvePreserveRegisteredBehaviorAndMaterializationPolicy()
    {
        WorldTopology topology = Topology();
        var navigation = new HierarchicalNavigationPlanner(
            topology.Connectors,
            new ChebyshevLocalTravelTimeEstimator(12));
        ShipMaterializationPolicy materialization = MaterializationPolicy();

        CheckpointResult<RuntimePolicyManifestCheckpoint> captured =
            RuntimePolicyManifest.Capture(
                topology,
                navigation,
                [materialization],
                factRetentionCapacity: 128);
        CheckpointResult<ResolvedRuntimePolicies> resolved = RuntimePolicyManifest.Resolve(
            Assert.IsType<RuntimePolicyManifestCheckpoint>(captured.Value),
            topology,
            [Principal]);

        Assert.True(resolved.IsSuccess);
        ResolvedRuntimePolicies policies = Assert.IsType<ResolvedRuntimePolicies>(
            resolved.Value);
        Assert.Equal(128, policies.FactRetentionCapacity);
        ShipMaterializationPolicy restored = Assert.Single(policies.MaterializationPolicies);
        Assert.Equal(materialization.FacilityId, restored.FacilityId);
        Assert.Equal(materialization.PrincipalId, restored.PrincipalId);
        Assert.Equal(materialization.Position, restored.Position);
        Assert.Equal(materialization.BaseController, restored.BaseController);
        Assert.Equal(
            materialization.AllowedDesigns.Single().Value.CargoCapacity,
            restored.AllowedDesigns.Single().Value.CargoCapacity);
        Assert.Equal(
            materialization.AllowedDesigns.Single().Value.ManeuverCapability,
            restored.AllowedDesigns.Single().Value.ManeuverCapability);
        Assert.Equal(
            materialization.AllowedDesigns.Single().Value.SensorRadiusUnits,
            restored.AllowedDesigns.Single().Value.SensorRadiusUnits);
        var planned = Assert.IsType<NavigationPlanResult.Planned>(
            policies.Navigation.Plan(new NavigationRequest(
                new ShipId(1),
                Position(1, 0, 0),
                new NavigationDestination.Position(Position(1, 3, 5)),
                SimulationTime.Zero)));
        Assert.Equal(new SimulationDuration(60), planned.Plan.TotalDuration);
    }

    [Fact]
    public void CaptureRejectsUnregisteredNavigationImplementation()
    {
        CheckpointResult<RuntimePolicyManifestCheckpoint> result =
            RuntimePolicyManifest.Capture(
                Topology(),
                new UnregisteredPlanner(),
                [],
                factRetentionCapacity: 8);

        Assert.False(result.IsSuccess);
        Assert.Equal("$.checkpoint.runtimePolicies.navigation", result.Failure!.Path);
    }

    [Fact]
    public void CaptureRejectsHierarchicalPlannerBoundToDifferentTopology()
    {
        WorldTopology topology = Topology();
        var navigation = new HierarchicalNavigationPlanner(
            new ConnectorTopology([], []),
            new ChebyshevLocalTravelTimeEstimator(1));

        CheckpointResult<RuntimePolicyManifestCheckpoint> result =
            RuntimePolicyManifest.Capture(topology, navigation, [], 8);

        Assert.False(result.IsSuccess);
        Assert.Equal("$.checkpoint.runtimePolicies.navigation.topology", result.Failure!.Path);
    }

    [Fact]
    public void ResolveRejectsUnknownNavigationKindOrVersion()
    {
        RuntimePolicyManifestCheckpoint checkpoint = Manifest();
        var unknownKind = checkpoint with
        {
            Navigation = checkpoint.Navigation! with { Kind = "unknown" },
        };
        var unknownVersion = checkpoint with
        {
            Navigation = checkpoint.Navigation! with { BehaviorVersion = 2 },
        };

        Assert.Equal(
            "$.checkpoint.runtimePolicies.navigation.kind",
            RuntimePolicyManifest.Resolve(unknownKind, Topology(), [Principal]).Failure!.Path);
        Assert.Equal(
            "$.checkpoint.runtimePolicies.navigation.behaviorVersion",
            RuntimePolicyManifest.Resolve(unknownVersion, Topology(), [Principal]).Failure!.Path);
    }

    [Fact]
    public void ResolveRejectsUnknownTravelTimeKindOrVersion()
    {
        RuntimePolicyManifestCheckpoint checkpoint = Manifest();
        var unknownKind = checkpoint with
        {
            TravelTime = checkpoint.TravelTime! with { Kind = "unknown" },
        };
        var unknownVersion = checkpoint with
        {
            TravelTime = checkpoint.TravelTime! with { BehaviorVersion = 2 },
        };

        Assert.Equal(
            "$.checkpoint.runtimePolicies.travelTime.kind",
            RuntimePolicyManifest.Resolve(unknownKind, Topology(), [Principal]).Failure!.Path);
        Assert.Equal(
            "$.checkpoint.runtimePolicies.travelTime.behaviorVersion",
            RuntimePolicyManifest.Resolve(unknownVersion, Topology(), [Principal]).Failure!.Path);
    }

    [Fact]
    public void ResolveRejectsInvalidFactRetentionCapacity()
    {
        RuntimePolicyManifestCheckpoint checkpoint = Manifest() with
        {
            FactRetentionCapacity = 0,
        };

        CheckpointResult<ResolvedRuntimePolicies> result =
            RuntimePolicyManifest.Resolve(checkpoint, Topology(), [Principal]);

        Assert.False(result.IsSuccess);
        Assert.Equal(
            "$.checkpoint.runtimePolicies.factRetentionCapacity",
            result.Failure!.Path);
    }

    [Fact]
    public void ResolveRejectsMaterializationPolicyWithUnknownReferences()
    {
        RuntimePolicyManifestCheckpoint checkpoint = Manifest();
        MaterializationPolicyCheckpoint policy = Assert.IsType<MaterializationPolicyCheckpoint>(
            Assert.Single(checkpoint.MaterializationPolicies));
        var unknownPrincipal = Copy(checkpoint, policy with { PrincipalId = new PrincipalId(9) });
        var unknownSystem = Copy(checkpoint, policy with { SystemId = new SystemId(9) });

        Assert.Equal(
            "$.checkpoint.runtimePolicies.materializationPolicies[0].principalId",
            RuntimePolicyManifest.Resolve(unknownPrincipal, Topology(), [Principal])
                .Failure!.Path);
        Assert.Equal(
            "$.checkpoint.runtimePolicies.materializationPolicies[0].systemId",
            RuntimePolicyManifest.Resolve(unknownSystem, Topology(), [Principal])
                .Failure!.Path);
    }

    [Fact]
    public void ResolveRejectsDuplicateFacilityAndDesignIdentity()
    {
        RuntimePolicyManifestCheckpoint checkpoint = Manifest();
        MaterializationPolicyCheckpoint policy = Assert.IsType<MaterializationPolicyCheckpoint>(
            Assert.Single(checkpoint.MaterializationPolicies));
        var duplicateFacility = checkpoint with
        {
            MaterializationPolicies = [policy, policy],
        };
        ShipDesignPolicyCheckpoint design = Assert.IsType<ShipDesignPolicyCheckpoint>(
            Assert.Single(checkpoint.ShipDefinitions!));
        var duplicateDesign = checkpoint with { ShipDefinitions = [design, design] };

        Assert.Equal(
            "$.checkpoint.runtimePolicies.materializationPolicies[1].facilityId",
            RuntimePolicyManifest.Resolve(duplicateFacility, Topology(), [Principal])
                .Failure!.Path);
        Assert.Equal(
            "$.checkpoint.runtimePolicies.shipDefinitions[1].id",
            RuntimePolicyManifest.Resolve(duplicateDesign, Topology(), [Principal])
                .Failure!.Path);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(ShipManeuverCapability.CurrentBehaviorVersion + 1)]
    public void ResolveRejectsUnsupportedManeuverBehaviorVersion(int behaviorVersion)
    {
        RuntimePolicyManifestCheckpoint checkpoint = Manifest();
        MaterializationPolicyCheckpoint policy = Assert.IsType<MaterializationPolicyCheckpoint>(
            Assert.Single(checkpoint.MaterializationPolicies));
        ShipDesignPolicyCheckpoint design = Assert.IsType<ShipDesignPolicyCheckpoint>(
            Assert.Single(checkpoint.ShipDefinitions!));
        ShipManeuverCapabilityCheckpoint capability =
            Assert.IsType<ShipManeuverCapabilityCheckpoint>(design.ManeuverCapability);
        RuntimePolicyManifestCheckpoint invalid = checkpoint with
        {
            ShipDefinitions = [design with { ManeuverCapability = capability with { BehaviorVersion = behaviorVersion } }],
        };

        CheckpointResult<ResolvedRuntimePolicies> result =
            RuntimePolicyManifest.Resolve(invalid, Topology(), [Principal]);

        Assert.Equal(
            "$.checkpoint.runtimePolicies.shipDefinitions[0].maneuverCapability.behaviorVersion",
            result.Failure!.Path);
    }

    private static RuntimePolicyManifestCheckpoint Manifest() =>
        Assert.IsType<RuntimePolicyManifestCheckpoint>(RuntimePolicyManifest.Capture(
            Topology(),
            new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(10)),
            [MaterializationPolicy()],
            64).Value);

    private static RuntimePolicyManifestCheckpoint Copy(
        RuntimePolicyManifestCheckpoint source,
        MaterializationPolicyCheckpoint policy) =>
        source with { MaterializationPolicies = [policy] };

    private static ShipMaterializationPolicy MaterializationPolicy() => new(
        new FacilityId(1),
        Principal,
        Position(1, 10, 20),
        new ActorController(ActorControllerKind.Autonomous, new CommandSourceId("yard")),
        InitialShipOrderPolicy.NoInitialOrder,
        [
            new ShipDesign(
                new ConstructionDesignId(1),
                "Scout",
                new ConstructionRecipe(
                    [new KeyValuePair<MaterialId, Quantity>(new MaterialId(1), new Quantity(2))],
                    new Work(3)),
                new Quantity(4),
                GameSessionTestFixture.ManeuverCapability, sensorRadiusUnits: 10_000, pickupRangeUnits: 5_000),
        ]);

    private static WorldTopology Topology() => new(
        [new StarSystem(new SystemId(1), "One")],
        new ConnectorTopology([], []));

    private static SystemPosition Position(ulong systemId, long x, long y) =>
        new(
            new SystemId(systemId),
            new SpatialPosition(new SpatialCoordinate(x), new SpatialCoordinate(y)));

    private sealed class UnregisteredPlanner : ISpatialNavigationPlanner
    {
        /// <inheritdoc />
        public NavigationPlanResult Plan(NavigationRequest request) =>
            new NavigationPlanResult.Unreachable(NavigationFailureReason.NoConnectorPath);
    }
}
