using System.Collections.ObjectModel;
using GalaxyCommand.Content;

namespace GalaxyCommand.Simulation;

/// <summary>
/// Client-owned selection and fact-cursor input for one presentation refresh.
/// </summary>
public sealed record GamePresentationRequest
{
    private static readonly ReadOnlyCollection<EntityId> EmptyEntities = Array.AsReadOnly(Array.Empty<EntityId>());

    /// <summary>
    /// Creates one validated observer-scoped presentation request.
    /// </summary>
    public GamePresentationRequest(
        PrincipalId observerPrincipalId,
        IEnumerable<ShipId> selectedShipIds,
        ShipId? focusedShipId,
        GameFactSequence? factCursor,
        int maximumFactCount)
        : this(observerPrincipalId, selectedShipIds, focusedShipId, factCursor, maximumFactCount, [])
    {
    }

    /// <summary>Validates both the ship command-context set and the independent entity inspection set.</summary>
    public GamePresentationRequest(
        PrincipalId observerPrincipalId,
        IEnumerable<ShipId> selectedShipIds,
        ShipId? focusedShipId,
        GameFactSequence? factCursor,
        int maximumFactCount,
        IEnumerable<EntityId> selectedEntityIds,
        EntityId? focusedEntityId = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(observerPrincipalId.Value);
        ArgumentNullException.ThrowIfNull(selectedShipIds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumFactCount);

        ShipId[] requested = selectedShipIds.ToArray();
        foreach (ShipId shipId in requested)
        {
            ArgumentOutOfRangeException.ThrowIfZero(shipId.Value);
        }

        ShipId[] ordered = requested
            .OrderBy(shipId => shipId.Value)
            .ToArray();
        for (int index = 1; index < ordered.Length; index++)
        {
            if (ordered[index - 1] == ordered[index])
            {
                throw new ArgumentException(
                    $"Duplicate selected ship {ordered[index]}.",
                    nameof(selectedShipIds));
            }
        }

        if (focusedShipId is { } focused)
        {
            ArgumentOutOfRangeException.ThrowIfZero(focused.Value);
            if (!ordered.Contains(focused))
            {
                throw new ArgumentException(
                    "The focused ship must be selected.",
                    nameof(focusedShipId));
            }
        }

        ObserverPrincipalId = observerPrincipalId;
        SelectedShipIds = new ReadOnlyCollection<ShipId>(ordered);
        FocusedShipId = focusedShipId;
        SelectedEntityIds = CanonicalizeEntities(selectedEntityIds, focusedEntityId);
        FocusedEntityId = focusedEntityId;
        FactCursor = factCursor;
        MaximumFactCount = maximumFactCount;
    }

    public PrincipalId ObserverPrincipalId { get; }

    public IReadOnlyList<ShipId> SelectedShipIds { get; }

    public ShipId? FocusedShipId { get; }

    public IReadOnlyList<EntityId> SelectedEntityIds { get; }

    public EntityId? FocusedEntityId { get; }

    public GameFactSequence? FactCursor { get; }

    public int MaximumFactCount { get; }

    /// <summary>Copies the selected set in identity order and requires its focus to be a selected member.</summary>
    private static ReadOnlyCollection<EntityId> CanonicalizeEntities(IEnumerable<EntityId> selectedEntityIds, EntityId? focusedEntityId)
    {
        ArgumentNullException.ThrowIfNull(selectedEntityIds);
        if (focusedEntityId is null && selectedEntityIds.TryGetNonEnumeratedCount(out int count) && count == 0)
            return EmptyEntities;

        HashSet<EntityId> selected = [];
        foreach (EntityId id in selectedEntityIds)
        {
            if (id.Value == 0) throw new ArgumentOutOfRangeException(nameof(selectedEntityIds), "Selected entity IDs must be nonzero.");
            if (!selected.Add(id)) throw new ArgumentException($"Duplicate selected entity {id}.", nameof(selectedEntityIds));
        }

        if (focusedEntityId is { } focused && !selected.Contains(focused))
            throw new ArgumentException("The focused entity must be selected.", nameof(focusedEntityId));

        return GameSnapshotCollection.Copy(selected.OrderBy(id => id.Value));
    }
}

/// <summary>A player sensor's system-local map area centered at its published position.</summary>
public readonly record struct SensorCoverageCircle(SystemPosition Center, ulong RadiusUnits);

/// <summary>
/// Immutable presentation-safe world state with authoritative relationship
/// diagnostics intentionally excluded.
/// </summary>
public sealed record GamePresentationWorldSnapshot
{
    internal GamePresentationWorldSnapshot(GameSnapshot world, IReadOnlyList<GameObservedShipSnapshot> ships,
        IReadOnlyList<ObservedSensorDeployableSnapshot> deployables,
        IReadOnlyList<CargoObjectView> cargoObjects,
        IReadOnlyList<CargoCollectionProgressView> cargoCollectionProgress,
        IReadOnlyList<SensorCoverageCircle> sensorCoverage)
    {
        ArgumentNullException.ThrowIfNull(world);
        Time = world.Time;
        Systems = world.Systems;
        ConnectorEndpoints = world.ConnectorEndpoints;
        TransitConnections = world.TransitConnections;
        Ships = ships;
        Deployables = deployables;
        CargoObjects = GameSnapshotCollection.Copy(cargoObjects);
        CargoCollectionProgress = GameSnapshotCollection.Copy(cargoCollectionProgress);
        SensorCoverage = sensorCoverage;
    }

    public SimulationTime Time { get; }

    public IReadOnlyList<GameSystemSnapshot> Systems { get; }

    public IReadOnlyList<ConnectorEndpointSnapshot> ConnectorEndpoints { get; }

    public IReadOnlyList<TransitConnectionSnapshot> TransitConnections { get; }

    public IReadOnlyList<GameObservedShipSnapshot> Ships { get; }

    public IReadOnlyList<ObservedSensorDeployableSnapshot> Deployables { get; }

    public IReadOnlyList<CargoObjectView> CargoObjects { get; }

    public IReadOnlyList<CargoCollectionProgressView> CargoCollectionProgress { get; }

    /// <summary>Current player-owned, positive-radius sensor areas for map presentation.</summary>
    public IReadOnlyList<SensorCoverageCircle> SensorCoverage { get; }

    public IReadOnlyList<ObservedStationSnapshot> Stations { get; internal init; } = [];
}

/// <summary>
/// Public principal identity safe for observer-scoped presentation.
/// </summary>
public sealed record RelationshipPrincipalPresentationSnapshot(
    PrincipalId Id,
    string Name);

/// <summary>
/// One other principal's directional treatment of the observer.
/// </summary>
public sealed record IncomingStandingPresentationSnapshot(
    PrincipalId AssessingPrincipalId,
    StandingValue Value,
    StandingBand Band);

/// <summary>
/// Immutable relationship view filtered for one observing principal.
/// </summary>
public sealed record RelationshipPresentationSnapshot
{
    internal RelationshipPresentationSnapshot(
        PrincipalId observerPrincipalId,
        IReadOnlyList<RelationshipPrincipalPresentationSnapshot> principals,
        IReadOnlyList<DiplomaticConditionSnapshot> diplomaticConditions,
        IReadOnlyList<IncomingStandingPresentationSnapshot> incomingStandings,
        IReadOnlyList<RelationshipGrantSnapshot> grantsIssuedToObserver)
    {
        ArgumentOutOfRangeException.ThrowIfZero(observerPrincipalId.Value);
        ArgumentNullException.ThrowIfNull(principals);
        ArgumentNullException.ThrowIfNull(diplomaticConditions);
        ArgumentNullException.ThrowIfNull(incomingStandings);
        ArgumentNullException.ThrowIfNull(grantsIssuedToObserver);
        ObserverPrincipalId = observerPrincipalId;
        Principals = principals;
        DiplomaticConditions = diplomaticConditions;
        IncomingStandings = incomingStandings;
        GrantsIssuedToObserver = grantsIssuedToObserver;
    }

    public PrincipalId ObserverPrincipalId { get; }

    public IReadOnlyList<RelationshipPrincipalPresentationSnapshot> Principals { get; }

    public IReadOnlyList<DiplomaticConditionSnapshot> DiplomaticConditions { get; }

    public IReadOnlyList<IncomingStandingPresentationSnapshot> IncomingStandings { get; }

    public IReadOnlyList<RelationshipGrantSnapshot> GrantsIssuedToObserver { get; }
}

/// <summary>
/// Resolution of client-owned selected ships against one world snapshot.
/// </summary>
public sealed record GamePresentationSelection
{
    internal GamePresentationSelection(
        IReadOnlyList<ShipId> requestedShipIds,
        IReadOnlyList<GameObservedShipSnapshot> resolvedShips,
        IReadOnlyList<ShipId> unresolvedShipIds,
        GameObservedShipSnapshot? focusedShip)
    {
        ArgumentNullException.ThrowIfNull(requestedShipIds);
        ArgumentNullException.ThrowIfNull(resolvedShips);
        ArgumentNullException.ThrowIfNull(unresolvedShipIds);
        RequestedShipIds = requestedShipIds;
        ResolvedShips = resolvedShips;
        UnresolvedShipIds = unresolvedShipIds;
        FocusedShip = focusedShip;
    }

    public IReadOnlyList<ShipId> RequestedShipIds { get; }

    public IReadOnlyList<GameObservedShipSnapshot> ResolvedShips { get; }

    public IReadOnlyList<ShipId> UnresolvedShipIds { get; }

    public GameObservedShipSnapshot? FocusedShip { get; }
}

/// <summary>
/// Immutable rendering-independent composition of presentation-safe world and
/// relationship state, local selection, and one incremental semantic-fact read.
/// </summary>
public sealed record GamePresentationSnapshot
{
    internal GamePresentationSnapshot(
        GamePresentationWorldSnapshot world,
        RelationshipPresentationSnapshot relationships,
        GamePresentationSelection selection,
        GamePresentationEntitySelection entitySelection,
        GamePresentationFactReadResult facts,
        IReadOnlyList<GamePresentationFactEnvelope> selectedShipFacts,
        GameFactSequence? nextFactCursor,
        DeployableActionPresentationSnapshot? deployableActions)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(relationships);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(entitySelection);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(selectedShipFacts);
        World = world;
        Relationships = relationships;
        Selection = selection;
        EntitySelection = entitySelection;
        Facts = facts;
        SelectedShipFacts = selectedShipFacts;
        NextFactCursor = nextFactCursor;
        DeployableActions = deployableActions;
    }

    public GamePresentationWorldSnapshot World { get; }

    public RelationshipPresentationSnapshot Relationships { get; }

    public GamePresentationSelection Selection { get; }

    public GamePresentationEntitySelection EntitySelection { get; }

    /// <summary>Advisory actions for the focused ship when the player can command it in a system.</summary>
    public DeployableActionPresentationSnapshot? DeployableActions { get; }

    public GamePresentationFactReadResult Facts { get; }

    public IReadOnlyList<GamePresentationFactEnvelope> SelectedShipFacts { get; }

    /// <summary>
    /// Cursor after all source facts inspected for this observer-scoped read,
    /// including facts withheld by the relationship privacy filter.
    /// </summary>
    public GameFactSequence? NextFactCursor { get; }
}

internal static class GamePresentationSnapshotFactory
{
    /// <summary>
    /// Composes one presentation-safe world, observer relationship projection,
    /// selection resolution, and filtered fact read.
    /// </summary>
    internal static GamePresentationSnapshot Create(
        GameSnapshot world,
        GamePresentationRequest request,
        GameFactReadResult facts,
        ShipSensorCoverageSnapshot coverage,
        IReadOnlyList<SensorCoverageCircle> sensorCoverage,
        IReadOnlyList<ObservedSensorDeployableSnapshot>? deployables = null,
        IReadOnlyList<CargoObjectView>? cargoObjects = null,
        IReadOnlyList<CargoCollectionProgressView>? cargoCollectionProgress = null,
        IReadOnlyList<ObservedStationSnapshot>? stations = null,
        DeployableActionPresentationSnapshot? deployableActions = null,
        IReadOnlyDictionary<ConstructionDesignId, QualifiedContentKey>? authoredShipDesigns = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(facts);

        var visible = new HashSet<ShipId>(coverage.VisibleShipIds);
        IReadOnlyList<GameObservedShipSnapshot> ships = GameSnapshotCollection.Copy(world.Ships
            .Where(ship => visible.Contains(ship.Id))
            .Select(ship => new GameObservedShipSnapshot(ship.EntityId, ship.Id, ship.PrincipalId,
                ship.DesignId, ship.Position, ship.Velocity, ship.Heading,
                ship.PrincipalId == request.ObserverPrincipalId ? ship : null)
            {
                DefinitionKey = authoredShipDesigns?.GetValueOrDefault(ship.DesignId),
            }));
        var shipsById = ships.ToDictionary(ship => ship.Id);
        var resolvedShips = new List<GameObservedShipSnapshot>();
        var unresolvedShipIds = new List<ShipId>();
        foreach (ShipId shipId in request.SelectedShipIds)
        {
            if (shipsById.TryGetValue(shipId, out GameObservedShipSnapshot? ship))
            {
                resolvedShips.Add(ship);
            }
            else
            {
                unresolvedShipIds.Add(shipId);
            }
        }

        GameObservedShipSnapshot? focusedShip = request.FocusedShipId is { } focused
            && shipsById.TryGetValue(focused, out GameObservedShipSnapshot? resolvedFocusedShip)
                ? resolvedFocusedShip
                : null;
        IReadOnlyList<GamePresentationFactEnvelope> visibleFacts = GameSnapshotCollection.Copy(
            facts.Facts.Where(fact => fact.PlayerDisclosure?.ObserverPrincipalId == request.ObserverPrincipalId
                && fact.PlayerDisclosure.Fact is not null)
                .Select(ProjectPresentationFact));
        var scopedFacts = new GamePresentationFactReadResult(
            visibleFacts, facts.OldestRetainedSequence, facts.NewestCommittedSequence, facts.CursorGap);
        var selectedIds = new HashSet<ShipId>(request.SelectedShipIds);
        IReadOnlyList<GamePresentationFactEnvelope> selectedShipFacts =
            GameSnapshotCollection.Copy(visibleFacts.Where(fact =>
                ReferencesSelectedShip(fact.Fact, selectedIds)));
        GameFactSequence? nextFactCursor = facts.Facts.Count > 0
            ? facts.Facts[^1].Sequence
            : request.FactCursor;

        var observedWorld = new GamePresentationWorldSnapshot(world, ships, deployables ?? Array.Empty<ObservedSensorDeployableSnapshot>(),
            cargoObjects ?? Array.Empty<CargoObjectView>(), cargoCollectionProgress ?? Array.Empty<CargoCollectionProgressView>(), sensorCoverage)
        { Stations = GameSnapshotCollection.Copy(stations ?? []) };
        return new GamePresentationSnapshot(
            observedWorld,
            CreateRelationshipPresentation(
                world.Relationships,
                request.ObserverPrincipalId),
            new GamePresentationSelection(
                request.SelectedShipIds,
                GameSnapshotCollection.Copy(resolvedShips),
                GameSnapshotCollection.Copy(unresolvedShipIds),
                focusedShip),
            GamePresentationEntitySelection.Resolve(observedWorld, request),
            scopedFacts,
            selectedShipFacts,
            nextFactCursor,
            deployableActions);
    }

    /// <summary>Redacts private start rejection reasons on read while preserving historical checkpoint receipts.</summary>
    private static GamePresentationFactEnvelope ProjectPresentationFact(GameFactEnvelope envelope)
    {
        GameFact payload = envelope.PlayerDisclosure!.Fact!;
        if (payload is PlayerCommandOutcomeFact { CommandKind: StartDialogueCommand.CommandKind, Status: CommandResultStatus.Rejected } rejected)
            payload = rejected with { RejectionCode = null };
        return new(envelope.Sequence, envelope.Timestamp, payload);
    }

    /// <summary>
    /// Projects public relationship state and observer-directed private state
    /// without exposing the observer's reverse assessments.
    /// </summary>
    private static RelationshipPresentationSnapshot CreateRelationshipPresentation(
        RelationshipSnapshot relationships,
        PrincipalId observerPrincipalId)
    {
        if (!relationships.Principals.Any(principal => principal.Id == observerPrincipalId))
        {
            throw new ArgumentException(
                $"Observer principal {observerPrincipalId} is not registered.",
                nameof(observerPrincipalId));
        }

        return new RelationshipPresentationSnapshot(
            observerPrincipalId,
            GameSnapshotCollection.Copy(relationships.Principals.Select(principal =>
                new RelationshipPrincipalPresentationSnapshot(
                    principal.Id,
                    principal.Name))),
            GameSnapshotCollection.Copy(relationships.DiplomaticConditions),
            GameSnapshotCollection.Copy(relationships.Standings
                .Where(standing => standing.SubjectPrincipalId == observerPrincipalId)
                .Select(standing => new IncomingStandingPresentationSnapshot(
                    standing.AssessingPrincipalId,
                    standing.Value,
                    standing.Band))),
            GameSnapshotCollection.Copy(relationships.Grants
                .Where(grant => grant.HolderPrincipalId == observerPrincipalId
                    && grant.IsIssued)));
    }

    private static bool ReferencesSelectedShip(
        GameFact fact,
        HashSet<ShipId> selectedIds) =>
        GetShipId(fact) is { } shipId && selectedIds.Contains(shipId);

    /// <summary>
    /// Resolves the ship identity carried by fact kinds that participate in
    /// selected-ship presentation filtering.
    /// </summary>
    internal static ShipId? GetShipId(GameFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        return fact switch
        {
            ObservedShipChangeFact observation => observation.ShipId,
            CargoCollectedFact collected => collected.ShipId,
            PlayerCargoCollectedFact collected => collected.ShipId,
            ShipOrderTransitionFact transition => transition.ShipId,
            ShipLocalMotionStartedFact started => started.ShipId,
            ShipLocalMotionEndedFact ended => ended.ShipId,
            ShipWaypointArrivedFact waypoint => waypoint.ShipId,
            ShipCruiseEnteredFact entered => entered.ShipId,
            ShipCruiseDroppedOutFact droppedOut => droppedOut.ShipId,
            ShipConnectorTransitStartedFact started => started.ShipId,
            ShipConnectorTransitCompletedFact completed => completed.ShipId,
            EntityMaterializedFact materialized => materialized.ShipId,
            EntityRemovedFact removed => removed.ShipId,
            _ => null,
        };
    }
}
