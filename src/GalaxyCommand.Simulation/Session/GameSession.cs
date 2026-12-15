namespace GalaxyCommand.Simulation;

/// <summary>
/// Persistent rendering-independent boundary for one running game.
/// </summary>
public sealed partial class GameSession : IGameplayCommandHandler, IDisposable
{
    private readonly GameFactStore _facts;
    private readonly ActorOrderRuntimeCoordinator _runtime;
    private readonly DeterministicRandomOwner _random;
    private readonly GameplayCommandProcessor _commands;
    private readonly SpatialInteractionRegistration _spatialInteractions;
    private readonly AuthoredSaveContent? _authoredSaveContent;

    /// <summary>Fixed host performance binding, deliberately absent from authoritative checkpoints.</summary>
    internal InteractionBatchExecution? InteractionExecution { get; }

    internal AuthoredSaveContent? AuthoredContent => _authoredSaveContent;

    internal PrincipalId PlayerPrincipalId => _runtime.PlayerObserverPrincipalId;

    internal CommandSource PlayerCommandSource => _playerCommandSource;

    /// <summary>
    /// Creates one clean authoritative session from validated setup, including
    /// the setup's required deterministic random root.
    /// </summary>
    public GameSession(GameSessionSetup setup, ISpatialNavigationPlanner navigation)
        : this(setup, navigation, null) { }

    /// <summary>
    /// Creates a session with fixed, optional pure forecast execution tuning. Null selects
    /// serial execution. Domain callbacks and authoritative commits remain serial; tuning
    /// is not authoritative checkpoint state and must be selected again on restore.
    /// </summary>
    public GameSession(GameSessionSetup setup, ISpatialNavigationPlanner navigation,
        InteractionBatchExecution? interactionExecution)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _authoredSaveContent = setup.AuthoredSaveContent;
        InteractionExecution = interactionExecution;
        _spatialInteractions = new SpatialInteractionRegistration();
        _facts = new GameFactStore(setup.FactRetentionCapacity);
        _runtime = new ActorOrderRuntimeCoordinator(setup, navigation, _facts);
        DialogueDefinitions = setup.DialogueDefinitions;
        _dialogue = new DialogueOwner(DialogueDefinitions);
        _playerCommandSource = setup.PlayerCommandSource;
        _runtime.BindManualFlightPlayer(_playerCommandSource);
        _runtime.ObservationTimestampCompleted = CompletePlayerDisclosure;
        _runtime.NextObservationBoundary = FindNextDeployableObservationBoundary;
        _random = new DeterministicRandomOwner(setup.RandomRootSeed);
        _runtime.InitializeCargoAuthority(_random);
        _commands = new GameplayCommandProcessor(this, _facts);
        _runtime.BindAutonomousCargoCommands(_commands);
        _spatialInteractions.AttachMutationGuard(EnsureCanMutate);
        _runtime.AttachSpatialInteractions(_spatialInteractions, this);
        CommitDeployableObservations();
    }

    /// <summary>
    /// Publishes owners that were restored and validated independently, then
    /// restores command admission against the assembled session boundary.
    /// </summary>
    private GameSession(
        GameFactStore facts,
        ActorOrderRuntimeCoordinator runtime,
        DeterministicRandomOwner random,
        CommandAdmissionCheckpoint commandAdmission,
        SpatialInteractionRegistration spatialInteractions,
        InteractionBatchExecution? interactionExecution,
        PlayerObservationCheckpoint observation,
        DialogueOwner dialogue,
        DialogueDefinitionCatalog dialogueDefinitions,
        AuthoredSaveContent? authoredSaveContent)
    {
        _authoredSaveContent = authoredSaveContent;
        InteractionExecution = interactionExecution;
        _spatialInteractions = spatialInteractions;
        _facts = facts;
        _runtime = runtime;
        DialogueDefinitions = dialogueDefinitions;
        _dialogue = dialogue;
        _playerCommandSource = observation.PlayerCommandSource;
        _runtime.BindManualFlightPlayer(_playerCommandSource);
        foreach (ObservedSensorDeployableSnapshot item in observation.Deployables!)
            _deployableObservations.Add(item.View.EntityId, item);
        foreach (ObservedStationSnapshot item in observation.Stations ?? [])
            _stationObservations.Add(item.View.EntityId, item);
        _runtime.ObservationTimestampCompleted = CompletePlayerDisclosure;
        _runtime.NextObservationBoundary = FindNextDeployableObservationBoundary;
        _random = random;
        CheckpointResult<GameplayCommandProcessor> commands =
            GameplayCommandProcessor.RestoreCheckpoint(
                commandAdmission,
                this,
                facts);
        if (!commands.IsSuccess)
        {
            throw new InvalidOperationException(commands.Failure!.Message);
        }

        _commands = commands.Value!;
        _runtime.BindAutonomousCargoCommands(_commands);
        _spatialInteractions.AttachMutationGuard(EnsureCanMutate);
        _runtime.AttachSpatialInteractions(_spatialInteractions, this);
    }

    /// <summary>
    /// Registers one distinct gameplay domain with the session-wide interest allocator.
    /// The caller owns interest intent and effects. Duplicate domain names are rejected.
    /// </summary>
    public InteractionInterestOwner RegisterSpatialInteractionDomain(string domainKind)
    {
        EnsureCanMutate();
        if (domainKind == ActorOrderRuntimeCoordinator.ManualMotionDomain)
            throw new ArgumentException("The manual flight motion domain is session-owned.", nameof(domainKind));
        return _spatialInteractions.Register(domainKind);
    }

    /// <summary>Finds a consumer-owned domain store for rebind after restore. Managed action stores reject external mutation access.</summary>
    public InteractionInterestOwner? GetSpatialInteractionDomain(string domainKind)
    {
        EnsureHealthy();
        if (_runtime.IsManagedSpatialDomain(domainKind))
            throw new InvalidOperationException("The sensor action owner retains exclusive mutation authority over its interests.");
        return _spatialInteractions.Get(domainKind);
    }

    /// <summary>Binds an external pure evaluator to a consumer-owned store, including after restore. Managed action domains reject replacement.</summary>
    public void BindSpatialInteractionDomain(string domainKind, ISpatialInteractionDomainEvaluator evaluator)
    {
        EnsureCanMutate();
        ArgumentNullException.ThrowIfNull(evaluator);
        if (_runtime.IsManagedSpatialDomain(domainKind))
            throw new InvalidOperationException("The sensor action owner supplies its own evaluation behavior.");
        _spatialInteractions.Bind(domainKind, evaluator);
    }

    /// <summary>Releases movement notification subscriptions. Disposed sessions reject further authoritative operations.</summary>
    public void Dispose()
    {
        _runtime.Dispose();
        _pendingGroupMove?.Dispose();
        _pendingMove?.Dispose();
    }

    public SimulationTime CurrentTime => _runtime.CurrentTime;

    public IReadOnlyList<GameEventRecord> EventRecords => _runtime.EventRecords;

    public IReadOnlyList<GameplayCommandRecord> CommandRecords => _commands.Records;

    /// <summary>
    /// Reports whether the session remains safe for authoritative mutation and
    /// checkpoint capture.
    /// </summary>
    public bool IsHealthy => _runtime.IsHealthy && _dialogue.IsHealthy;

    public ShipId? ResolveShip(EntityId entityId) =>
        _runtime.ResolveShip(entityId);

    public EntityId? ResolveEntity(ShipId shipId) =>
        _runtime.ResolveEntity(shipId);

    internal InventoryCommitBatchResult CommitInventoryMutations(
        IEnumerable<InventoryMutationProposal> proposals)
    {
        EnsureCanMutate();
        return _runtime.CommitInventoryMutations(proposals);
    }

    /// <summary>Captures committed deployable views and sources for the observation owner; this is an authoritative diagnostic surface.</summary>
    public SensorDeployableObservationSnapshot CaptureSensorDeployableObservation()
    {
        EnsureHealthy();
        return _runtime.CaptureSensorObservation();
    }

    /// <summary>
    /// Removes one live entity through deterministic cross-owner cleanup and
    /// returns the prior receipt when the same removal is repeated.
    /// </summary>
    public EntityRemovalResult RemoveEntity(EntityRemovalRequest request)
    {
        EnsureCanMutate();
        ArgumentNullException.ThrowIfNull(request);
        // The subject must survive cleanup as observation evidence; coverage
        // still comes from the completed post-removal source set.
        GameShipSnapshot? subject = _runtime.CaptureSnapshot().Ships.FirstOrDefault(ship => ship.EntityId == request.EntityId);
        if (subject is not null) _removedObservationShips[subject.Id] = subject;
        try { return _runtime.RemoveEntity(request); }
        finally { CompletePlayerDisclosureIfIdle(); }
    }

    /// <summary>
    /// Commits one idempotent batch of directional standing effects and returns
    /// its prior result when the same batch is delivered again.
    /// </summary>
    public StandingChangeBatchResult CommitStandingChanges(
        StandingChangeBatch batch)
    {
        EnsureCanMutate();
        StandingChangeBatchResult result = _runtime.CommitStandingChanges(batch);
        CompletePlayerDisclosureIfIdle();
        return result;
    }

    /// <summary>
    /// Commits one idempotent batch of mutual diplomacy and explicit grant
    /// effects and returns its prior result when delivered again.
    /// </summary>
    public RelationshipPolicyChangeBatchResult CommitRelationshipPolicyChanges(
        RelationshipPolicyChangeBatch batch)
    {
        EnsureCanMutate();
        RelationshipPolicyChangeBatchResult result = _runtime.CommitRelationshipPolicyChanges(batch);
        CompletePlayerDisclosureIfIdle();
        return result;
    }

    /// <summary>
    /// Returns the current mutual diplomatic condition for two principals.
    /// </summary>
    public DiplomaticCondition GetDiplomaticCondition(
        PrincipalId firstPrincipalId,
        PrincipalId secondPrincipalId) =>
        _runtime.GetDiplomaticCondition(firstPrincipalId, secondPrincipalId);

    /// <summary>
    /// Reports whether an issued grant of the requested kind is currently
    /// effective for the directional principal pair.
    /// </summary>
    public bool HasEffectiveRelationshipGrant(
        PrincipalId issuerPrincipalId,
        PrincipalId holderPrincipalId,
        RelationshipGrantKind kind) =>
        _runtime.HasEffectiveRelationshipGrant(
            issuerPrincipalId,
            holderPrincipalId,
            kind);

    /// <summary>
    /// Advances through completed timestamps up to target, stopping at the earliest active
    /// controlled interval end until its owning domain explicitly renews or releases motion.
    /// Reconciles player observation at completed and derived coverage boundaries.
    /// </summary>
    public RunReport AdvanceTo(SimulationTime target)
    {
        EnsureCanMutate();
        RunReport report = _runtime.AdvanceTo(target);
        CompletePlayerDisclosureIfIdle();
        return report;
    }

    public GameSnapshot CaptureSnapshot()
    {
        EnsureHealthy();
        return _runtime.CaptureSnapshot();
    }

    /// <summary>
    /// Captures a presentation-safe world and observer-scoped relationship and
    /// fact projections after the current authoritative commit boundary. The
    /// request must use the bound player principal; selection resolves only
    /// detected contacts and fact envelopes contain no raw causes.
    /// </summary>
    public GamePresentationSnapshot CapturePresentation(
        GamePresentationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        GameSnapshot world = CaptureSnapshot();
        if (request.ObserverPrincipalId != world.Relationships.PlayerPrincipalId)
            throw new ArgumentException("Player presentation must use the session's bound player principal.", nameof(request));
        GameFactReadResult facts = ReadFactsAfter(
            request.FactCursor,
            request.MaximumFactCount);
        IReadOnlyList<ObservedSensorDeployableSnapshot> deployables = CaptureObservedDeployables();
        var (shipCoverage, sensorCoverage) = _runtime.CapturePresentationCoverage(world, request.ObserverPrincipalId);
        return GamePresentationSnapshotFactory.Create(world, request, facts,
            shipCoverage, sensorCoverage, deployables,
            CaptureVisibleCargo(), CaptureCargoCollectionProgress(), CaptureObservedStations(),
            _runtime.CaptureDeployableActions(request.FocusedShipId, _playerCommandSource, deployables),
            _authoredSaveContent?.Ships);
    }

    /// <summary>
    /// Admits gameplay intent and freezes its player disclosure at the completed
    /// command boundary. Operations nested in scheduled work join at the engine's
    /// completed timestamp instead of exposing a partially processed phase.
    /// </summary>
    public GameplayCommandRecord SubmitCommand(
        CommandSource source,
        GameplayCommand command)
    {
        EnsureCanMutate();
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(command);
        GameplayCommandRecord result;
        try { result = _commands.Submit(CurrentTime, source, command); }
        catch
        {
            if (command is StartDialogueCommand or SelectDialogueChoiceCommand or SuspendDialogueCommand or ResumeDialogueCommand)
            {
                _dialogue.Poison();
                _runtime.PoisonDialogueCommit();
            }
            throw;
        }
        CompletePlayerDisclosureIfIdle();
        return result;
    }

    public GameFactReadResult ReadFactsAfter(
        GameFactSequence? sequence,
        int maximumCount) =>
        _facts.ReadAfter(sequence, maximumCount);

    /// <summary>
    /// Captures one complete authoritative checkpoint at the current completed
    /// timestamp, or returns a typed failure without mutating the session.
    /// </summary>
    internal CheckpointResult<GameSessionCheckpoint> CaptureCheckpoint()
    {
        if (_pendingGroupMove is not null)
            return CheckpointResult<GameSessionCheckpoint>.Rejected(new("$.checkpoint", "Finish the pending group move before saving."));
        if (_pendingMove is not null)
            return CheckpointResult<GameSessionCheckpoint>.Rejected(new("$.checkpoint", "Finish the pending moves before saving."));
        if (!_dialogue.IsHealthy)
            return CheckpointResult<GameSessionCheckpoint>.Rejected(new("$.checkpoint.dialogue", "Dialogue owner is unhealthy."));
        GameFactStoreCheckpoint facts = _facts.CaptureCheckpoint();
        CheckpointResult<GameSessionRuntimeCheckpoint> runtime =
            _runtime.CaptureCheckpoint(facts.Capacity);
        if (!runtime.IsSuccess)
        {
            return CheckpointResult<GameSessionCheckpoint>.Rejected(runtime.Failure!);
        }

        GameSessionRuntimeCheckpoint value = runtime.Value!;
        var checkpoint = new GameSessionCheckpoint(
            value.Engine,
            value.RuntimePolicies,
            value.WorldTopology,
            value.Movement,
            value.Control,
            value.Orders,
            value.Lifecycle,
            value.Relationships,
            value.Economy,
            _random.CaptureCheckpoint(),
            facts,
            _commands.CaptureCheckpoint(),
            value.InventoryCommit,
            _spatialInteractions.CaptureCheckpoint(),
            new PlayerObservationCheckpoint(3, value.Relationships.PlayerPrincipalId, _playerCommandSource,
                Array.AsReadOnly(_deployableObservations.Values.OrderBy(item => item.View.EntityId.Value).ToArray()),
                Array.AsReadOnly(_stationObservations.Values.OrderBy(item => item.View.EntityId.Value).ToArray())), value.Cargo, value.CargoCollectionAttempts, value.CargoCollectionTargets, value.Stations, value.StationTargetContinuation, _dialogue.CaptureCheckpoint())
            { AuthoredContent = _authoredSaveContent, AutonomousCargoSelection = value.AutonomousCargoSelection,
                ManualFlight = _runtime.CaptureManualFlightCheckpoint() };
        return CheckpointResult<GameSessionCheckpoint>.Success(checkpoint);
    }

    /// <summary>
    /// Validates and assembles every owner in isolation, publishing a session
    /// only after all owner and cross-owner invariants succeed.
    /// </summary>
    internal static CheckpointResult<GameSession> RestoreCheckpoint(
        GameSessionCheckpoint checkpoint) =>
        RestoreCheckpointCore(checkpoint, definitions: null);

    /// <summary>Restores dialogue authority against current external definitions without replaying conversations or consequences.</summary>
    internal static CheckpointResult<GameSession> RestoreCheckpoint(GameSessionCheckpoint checkpoint,
        DialogueDefinitionCatalog dialogueDefinitions) => RestoreCheckpointCore(checkpoint, null, dialogueDefinitions: dialogueDefinitions);

    /// <summary>Supplies all current content dependencies and fresh host execution choices to isolated aggregate restore.</summary>
    internal static CheckpointResult<GameSession> RestoreCheckpoint(GameSessionCheckpoint checkpoint,
        PhysicalDefinitionCatalog? definitions, MaterialInventoryCompatibilityMap? materialCompatibility,
        InteractionBatchExecution? interactionExecution, DialogueDefinitionCatalog dialogueDefinitions) =>
        RestoreCheckpointCore(checkpoint, definitions, materialCompatibility, interactionExecution, dialogueDefinitions);

    internal static CheckpointResult<GameSession> RestoreCheckpoint(
        GameSessionCheckpoint checkpoint,
        PhysicalDefinitionCatalog definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        return RestoreCheckpointCore(checkpoint, definitions);
    }

    internal static CheckpointResult<GameSession> RestoreCheckpoint(
        GameSessionCheckpoint checkpoint,
        PhysicalDefinitionCatalog definitions,
        MaterialInventoryCompatibilityMap materialCompatibility)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(materialCompatibility);
        return RestoreCheckpointCore(
            checkpoint,
            definitions,
            materialCompatibility);
    }

    /// <summary>Restores authoritative owners while selecting fresh, fixed performance tuning outside the checkpoint.</summary>
    internal static CheckpointResult<GameSession> RestoreCheckpoint(GameSessionCheckpoint checkpoint,
        InteractionBatchExecution interactionExecution)
    {
        ArgumentNullException.ThrowIfNull(interactionExecution);
        return RestoreCheckpointCore(checkpoint, definitions: null, interactionExecution: interactionExecution);
    }

    /// <summary>Restores against current definitions with caller-selected pure forecast tuning.</summary>
    internal static CheckpointResult<GameSession> RestoreCheckpoint(GameSessionCheckpoint checkpoint,
        PhysicalDefinitionCatalog definitions, InteractionBatchExecution interactionExecution)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(interactionExecution);
        return RestoreCheckpointCore(checkpoint, definitions, interactionExecution: interactionExecution);
    }

    /// <summary>Restores mapped materials and current definitions with caller-selected pure forecast tuning.</summary>
    internal static CheckpointResult<GameSession> RestoreCheckpoint(GameSessionCheckpoint checkpoint,
        PhysicalDefinitionCatalog definitions, MaterialInventoryCompatibilityMap materialCompatibility,
        InteractionBatchExecution interactionExecution)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(materialCompatibility);
        ArgumentNullException.ThrowIfNull(interactionExecution);
        return RestoreCheckpointCore(checkpoint, definitions, materialCompatibility, interactionExecution);
    }

    /// <summary>
    /// Validates authoritative owners and behavior policies before assembly. Optional host
    /// execution tuning is passed only to the assembled session, never read from checkpoint state.
    /// </summary>
    private static CheckpointResult<GameSession> RestoreCheckpointCore(
        GameSessionCheckpoint checkpoint,
        PhysicalDefinitionCatalog? definitions,
        MaterialInventoryCompatibilityMap? materialCompatibility = null,
        InteractionBatchExecution? interactionExecution = null,
        DialogueDefinitionCatalog? dialogueDefinitions = null)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (checkpoint.Random is null)
        {
            return CheckpointResult<GameSession>.Rejected(
                new CheckpointValidationFailure(
                    "$.checkpoint.random",
                    "The deterministic random checkpoint is required."));
        }

        CheckpointResult<SpatialInteractionRegistration> spatialInteractions =
            SpatialInteractionRegistration.RestoreCheckpoint(checkpoint.SpatialInteractions);
        if (!spatialInteractions.IsSuccess)
            return CheckpointResult<GameSession>.Rejected(spatialInteractions.Failure!);

        // No current gameplay domain declares a stateful stream. Future owners
        // contribute their complete live-key sets at this aggregate boundary.
        CheckpointResult<DeterministicRandomOwner> random =
            DeterministicRandomOwner.RestoreCheckpoint(
                checkpoint.Random,
                new HashSet<RandomStreamKey>());
        if (!random.IsSuccess)
        {
            return CheckpointResult<GameSession>.Rejected(random.Failure!);
        }

        CheckpointResult<GameFactStore> facts =
            GameFactStore.RestoreCheckpoint(checkpoint.Facts);
        if (!facts.IsSuccess)
        {
            return CheckpointResult<GameSession>.Rejected(facts.Failure!);
        }

        if (checkpoint.Facts.Capacity
            != checkpoint.RuntimePolicies.FactRetentionCapacity)
        {
            return CheckpointResult<GameSession>.Rejected(
                new CheckpointValidationFailure(
                    "$.checkpoint.facts.capacity",
                    "Fact capacity disagrees with the runtime policy manifest."));
        }

        var runtimeCheckpoint = new GameSessionRuntimeCheckpoint(
            checkpoint.Engine,
            checkpoint.RuntimePolicies,
            checkpoint.WorldTopology,
            checkpoint.Movement,
            checkpoint.Control,
            checkpoint.Orders,
            checkpoint.Lifecycle,
            checkpoint.Relationships,
            checkpoint.Economy,
            checkpoint.InventoryCommit, checkpoint.Cargo, checkpoint.CargoCollectionAttempts, checkpoint.CargoCollectionTargets,
            checkpoint.Stations, checkpoint.StationTargetContinuation, checkpoint.AutonomousCargoSelection);
        CheckpointResult<ActorOrderRuntimeCoordinator> runtime = definitions is null
            ? ActorOrderRuntimeCoordinator.RestoreCheckpoint(
                runtimeCheckpoint,
                facts.Value!)
            : materialCompatibility is not null
                ? ActorOrderRuntimeCoordinator.RestoreCheckpoint(
                    runtimeCheckpoint,
                    facts.Value!,
                    definitions,
                    materialCompatibility)
            : ActorOrderRuntimeCoordinator.RestoreCheckpoint(
                runtimeCheckpoint,
                facts.Value!,
                definitions);
        if (!runtime.IsSuccess)
        {
            return CheckpointResult<GameSession>.Rejected(runtime.Failure!);
        }

        CheckpointValidationFailure? cargoFailure = runtime.Value!.RestoreCargoAuthority(random.Value!, checkpoint.Cargo, checkpoint.CargoCollectionAttempts, checkpoint.CargoCollectionTargets);
        if (cargoFailure is not null) return CheckpointResult<GameSession>.Rejected(cargoFailure);
        CheckpointValidationFailure? cargoAdmissionFailure = ValidateCargoAdmissionHistory(checkpoint);
        if (cargoAdmissionFailure is not null) return CheckpointResult<GameSession>.Rejected(cargoAdmissionFailure);
        CheckpointValidationFailure? stationAdmissionFailure = ValidateStationAdmission(checkpoint);
        if (stationAdmissionFailure is not null) return CheckpointResult<GameSession>.Rejected(stationAdmissionFailure);

        CheckpointValidationFailure? collectionFailure = ValidateCargoCollectionCheckpoint(checkpoint, definitions);
        if (collectionFailure is not null) return CheckpointResult<GameSession>.Rejected(collectionFailure);

        CheckpointValidationFailure? sensorFailure = ValidateSensorCheckpoint(checkpoint);
        if (sensorFailure is not null) return CheckpointResult<GameSession>.Rejected(sensorFailure);

        CheckpointValidationFailure? deliveryFailure = spatialInteractions.Value!.ValidateDeliveryHistory(
            runtime.Value!.CaptureInteractionReadView());
        if (deliveryFailure is not null) return CheckpointResult<GameSession>.Rejected(deliveryFailure);

        if (checkpoint.PlayerObservation is not { BehaviorVersion: 2 or 3 } observation
            || observation.PlayerCommandSource is not { Kind: CommandSourceKind.Player }
            || observation.ObserverPrincipalId != checkpoint.Relationships.PlayerPrincipalId)
            return CheckpointResult<GameSession>.Rejected(new CheckpointValidationFailure(
                "$.checkpoint.playerObservation", "Player observation binding is missing or inconsistent."));
        CheckpointValidationFailure? manualFlightFailure = runtime.Value!.RestoreManualFlightCheckpoint(checkpoint, observation.PlayerCommandSource);
        if (manualFlightFailure is not null) return CheckpointResult<GameSession>.Rejected(manualFlightFailure);
        if (!IsValidDeployableObservation(checkpoint, observation, runtime.Value!))
            return CheckpointResult<GameSession>.Rejected(new CheckpointValidationFailure(
                "$.checkpoint.playerObservation", "Retained deployable evidence is missing or inconsistent."));
        if (!IsValidStationObservation(checkpoint, observation, runtime.Value!))
            return CheckpointResult<GameSession>.Rejected(new CheckpointValidationFailure(
                "$.checkpoint.playerObservation", "Retained station exterior evidence is missing or inconsistent."));
        foreach (GameFactEnvelope? fact in checkpoint.Facts.RetainedFacts)
            if (fact is null || !IsValidPlayerDisclosure(fact, checkpoint, observation))
                return CheckpointResult<GameSession>.Rejected(new CheckpointValidationFailure(
                    "$.checkpoint.playerObservation", $"Retained fact disclosure {fact?.Sequence.Value} ({fact?.Fact.GetType().Name}) is missing or inconsistent."));

        dialogueDefinitions ??= new DialogueDefinitionCatalog([]);
        CheckpointResult<DialogueOwner> dialogue = DialogueOwner.RestoreCheckpoint(checkpoint.Dialogue, dialogueDefinitions,
            CaptureDialogueReadContext(runtime.Value!, observation.Stations ?? [], checkpoint));
        if (!dialogue.IsSuccess) return CheckpointResult<GameSession>.Rejected(dialogue.Failure!);
        if (checkpoint.Facts.RetainedFacts.Any(envelope => envelope is not null && (!IsValidDialogueCause(envelope, checkpoint.CommandAdmission)
            || envelope.Fact is DialogueFact fact && !dialogue.Value!.IsValidFact(fact))))
            return CheckpointResult<GameSession>.Rejected(new("$.checkpoint.dialogue", "Retained dialogue facts do not match authoritative receipts."));

        try
        {
            return CheckpointResult<GameSession>.Success(
                new GameSession(
                    facts.Value!,
                    runtime.Value!,
                    random.Value!,
                    checkpoint.CommandAdmission,
                    spatialInteractions.Value!,
                    interactionExecution,
                    observation,
                    dialogue.Value!,
                    dialogueDefinitions,
                    checkpoint.AuthoredContent));
        }
        catch (InvalidOperationException error)
        {
            return CheckpointResult<GameSession>.Rejected(
                new CheckpointValidationFailure(
                    "$.checkpoint.commandAdmission",
                    error.Message));
        }
    }

    GameplayCommandHandlingResult IGameplayCommandHandler.Handle(
        GameplayCommandEnvelope envelope)
    {
        EnsureCanMutate();
        return envelope.Command is StartDialogueCommand or SelectDialogueChoiceCommand or SuspendDialogueCommand or ResumeDialogueCommand
            ? HandleDialogue(envelope) : _runtime.Handle(envelope);
    }

    /// <summary>
    /// Prevents authoritative operations after a failed prepared commit.
    /// </summary>
    private void EnsureHealthy()
    {
        _runtime.ThrowIfUnhealthy();
        if (!_dialogue.IsHealthy) throw new InvalidOperationException("Dialogue owner is unhealthy after a failed prepared commit.");
    }
}
