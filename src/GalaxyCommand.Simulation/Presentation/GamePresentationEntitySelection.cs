namespace GalaxyCommand.Simulation;

/// <summary>One permitted entity record from the same immutable observation as the world view.</summary>
public abstract record GamePresentationEntity
{
    private GamePresentationEntity(EntityId entityId, SensorObservationState state)
    {
        EntityId = entityId;
        State = state;
    }

    public EntityId EntityId { get; }
    public SensorObservationState State { get; }

    public sealed record Ship(GameObservedShipSnapshot View) : GamePresentationEntity(View.EntityId, SensorObservationState.Live);
    public sealed record Station(ObservedStationSnapshot View) : GamePresentationEntity(View.View.EntityId, View.State);
    public sealed record Deployable(ObservedSensorDeployableSnapshot View) : GamePresentationEntity(View.View.EntityId, View.State);
    public sealed record Cargo(CargoObjectView View) : GamePresentationEntity(View.EntityId, SensorObservationState.Live);
}

/// <summary>Resolution of client-owned entity selection in canonical entity identity order.</summary>
public sealed record GamePresentationEntitySelection
{
    private static readonly GamePresentationEntitySelection Empty = new([], [], [], null);

    private GamePresentationEntitySelection(IReadOnlyList<EntityId> requestedEntityIds,
        IReadOnlyList<GamePresentationEntity> resolved, IReadOnlyList<EntityId> unresolvedEntityIds,
        GamePresentationEntity? focused)
    {
        RequestedEntityIds = requestedEntityIds;
        Resolved = resolved;
        UnresolvedEntityIds = unresolvedEntityIds;
        Focused = focused;
    }

    public IReadOnlyList<EntityId> RequestedEntityIds { get; }
    public IReadOnlyList<GamePresentationEntity> Resolved { get; }
    public IReadOnlyList<EntityId> UnresolvedEntityIds { get; }
    public GamePresentationEntity? Focused { get; }

    /// <summary>Resolves only typed records admitted into this snapshot's observer-scoped world.</summary>
    internal static GamePresentationEntitySelection Resolve(GamePresentationWorldSnapshot world, GamePresentationRequest request)
    {
        if (request.SelectedEntityIds.Count == 0) return Empty;

        var requested = request.SelectedEntityIds.ToHashSet();
        var available = new Dictionary<EntityId, GamePresentationEntity>();
        foreach (GameObservedShipSnapshot ship in world.Ships)
            if (requested.Contains(ship.EntityId)) available.Add(ship.EntityId, new GamePresentationEntity.Ship(ship));
        foreach (ObservedStationSnapshot station in world.Stations)
            if (requested.Contains(station.View.EntityId)) available.Add(station.View.EntityId, new GamePresentationEntity.Station(station));
        foreach (ObservedSensorDeployableSnapshot deployable in world.Deployables)
            if (requested.Contains(deployable.View.EntityId)) available.Add(deployable.View.EntityId, new GamePresentationEntity.Deployable(deployable));
        foreach (CargoObjectView cargo in world.CargoObjects)
            if (requested.Contains(cargo.EntityId)) available.Add(cargo.EntityId, new GamePresentationEntity.Cargo(cargo));

        var resolved = new List<GamePresentationEntity>();
        var unresolved = new List<EntityId>();
        foreach (EntityId id in request.SelectedEntityIds)
        {
            if (available.TryGetValue(id, out GamePresentationEntity? entity)) resolved.Add(entity);
            else unresolved.Add(id);
        }

        GamePresentationEntity? focused = request.FocusedEntityId is { } target ? available.GetValueOrDefault(target) : null;
        return new GamePresentationEntitySelection(request.SelectedEntityIds, GameSnapshotCollection.Copy(resolved),
            GameSnapshotCollection.Copy(unresolved), focused);
    }
}
