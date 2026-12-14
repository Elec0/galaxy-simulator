namespace GalaxyCommand.Simulation;

/// <summary>
/// Constructible ship definition. Ship-specific capabilities belong here rather
/// than in the shared construction pipeline.
/// </summary>
public sealed class ShipDesign : ConstructionDesign
{
    /// <summary>
    /// Creates a constructible ship definition with explicit cargo and
    /// maneuver capability, sensor radius, and independent pickup range in meters.
    /// Zero ranges cover only the ship's exact local position.
    /// </summary>
    public ShipDesign(
        ConstructionDesignId id,
        string name,
        ConstructionRecipe recipe,
        Quantity cargoCapacity,
        ShipManeuverCapability maneuverCapability,
        ulong sensorRadiusUnits,
        ulong pickupRangeUnits,
        StationConstructionCapability? stationConstructionCapability = null)
        : this(id, name, recipe, cargoCapacity, maneuverCapability, sensorRadiusUnits,
            pickupRangeUnits, false, stationConstructionCapability)
    {
    }

    /// <summary>Creates a ship definition with an explicit policy for autonomous salvage selection.</summary>
    public ShipDesign(
        ConstructionDesignId id,
        string name,
        ConstructionRecipe recipe,
        Quantity cargoCapacity,
        ShipManeuverCapability maneuverCapability,
        ulong sensorRadiusUnits,
        ulong pickupRangeUnits,
        bool autonomousCargoCollection,
        StationConstructionCapability? stationConstructionCapability = null)
        : base(id, name, recipe)
    {
        ArgumentNullException.ThrowIfNull(maneuverCapability);
        CargoCapacity = cargoCapacity;
        ManeuverCapability = maneuverCapability;
        SensorRadiusUnits = sensorRadiusUnits;
        PickupRangeUnits = pickupRangeUnits;
        StationConstructionCapability = stationConstructionCapability;
        AutonomousCargoCollectionPolicy = autonomousCargoCollection ? true : null;
    }

    public Quantity CargoCapacity { get; }

    public ShipManeuverCapability ManeuverCapability { get; }

    public ulong SensorRadiusUnits { get; }

    public ulong PickupRangeUnits { get; }

    public StationConstructionCapability? StationConstructionCapability { get; }

    public bool AutonomousCargoCollection => AutonomousCargoCollectionPolicy == true;

    // An absent opt-in preserves the shape of earlier station-provider checkpoints.
    internal bool? AutonomousCargoCollectionPolicy { get; init; }
}

public sealed record Ship(
    ShipId Id,
    OrganizationId OrganizationId,
    ConstructionDesignId DesignId,
    LocationId LocationId,
    InventoryId CargoInventoryId);

/// <summary>
/// Deterministic ownership of persistent ships and their freighter state.
/// </summary>
public sealed class ShipRegistry
{
    private readonly SortedDictionary<ShipId, Ship> _ships =
        new(EntityIdComparer<ShipId>.Instance);
    private readonly SortedDictionary<ShipId, Freighter> _freighters =
        new(EntityIdComparer<ShipId>.Instance);

    public int Count => _ships.Count;

    public IEnumerable<ShipId> FreighterIds => _freighters.Keys;

    public void AddFreighter(Ship ship)
    {
        ArgumentNullException.ThrowIfNull(ship);
        AddFreighter(ship.Id, ship.LocationId, ship.CargoInventoryId);
        _ships.Add(ship.Id, ship);
    }

    /// <summary>
    /// Registers logistics capability for a session-owned ship without
    /// importing the acceptance-only organization ship record.
    /// </summary>
    public void AddFreighter(
        ShipId shipId,
        LocationId locationId,
        InventoryId cargoInventoryId)
    {
        if (_freighters.ContainsKey(shipId))
        {
            throw new InvalidOperationException($"Duplicate freighter {shipId}.");
        }

        _freighters.Add(
            shipId,
            new Freighter(shipId, locationId, cargoInventoryId));
    }

    public Ship? GetShip(ShipId shipId) => _ships.GetValueOrDefault(shipId);

    public Freighter? GetFreighter(ShipId shipId) => _freighters.GetValueOrDefault(shipId);

    /// <summary>
    /// Captures only logistics capability; authoritative ship identity and cargo
    /// ownership are validated against the entity-lifecycle owner during load.
    /// </summary>
    internal IReadOnlyList<TransportFreighterCheckpoint> CaptureFreighterCheckpoints() =>
        _freighters.Values.Select(freighter => new TransportFreighterCheckpoint(
            freighter.ShipId,
            freighter.LocationId,
            freighter.CargoInventoryId,
            freighter.ActiveJobId)).ToArray();

    /// <summary>
    /// Directly restores validated freighter capability without registering
    /// acceptance-only ship records or assigning transport work.
    /// </summary>
    internal static ShipRegistry RestoreFreightersDirect(
        IEnumerable<Freighter> freighters)
    {
        var ships = new ShipRegistry();
        foreach (Freighter freighter in freighters)
        {
            ships._freighters.Add(freighter.ShipId, freighter);
        }

        return ships;
    }

    internal bool RemoveFreighter(ShipId shipId)
    {
        bool removed = _freighters.Remove(shipId);
        _ships.Remove(shipId);
        return removed;
    }
}
