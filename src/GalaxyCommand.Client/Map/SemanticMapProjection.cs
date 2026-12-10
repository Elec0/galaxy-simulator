using System.Globalization;
using GalaxyCommand.Content;
using GalaxyCommand.Simulation;

namespace GalaxyCommand.Client;

internal enum SemanticMapRecordKind { System, Ship, Station, Deployable, Cargo, Connector }

/// <summary>Identifies an entity or a public navigation record without mixing their ID domains.</summary>
internal readonly record struct SemanticMapIdentity(SemanticMapRecordKind Kind, ulong Value)
{
    internal bool IsEntity => Kind is SemanticMapRecordKind.Ship or SemanticMapRecordKind.Station
        or SemanticMapRecordKind.Deployable or SemanticMapRecordKind.Cargo;
}

internal sealed record SemanticMapGroup(SystemId? System, string SystemName, SemanticMapRecordKind Kind,
    string KindName, IReadOnlyList<SemanticMapRecord> Records);

/// <summary>Inspectable data detached from the simulation facade's current observer snapshot.</summary>
internal sealed record SemanticMapRecord(SemanticMapIdentity Identity, SystemId? System, string SystemName,
    SystemPosition? Position, string DisplayName, SensorObservationState? Observation,
    SimulationTime? ObservedAt, ShipId? ShipId, Quantity? CargoQuantity)
{
    /// <summary>Describes the captured observation without treating its changing state as its sort name.</summary>
    internal string RowText(SystemMapObservationText text) => Observation is null ? DisplayName
        : ShipId is not null
            ? text("ui.map.record_ship_row", ("name", DisplayName), ("state", ObservationText(text)))
            : text("ui.map.record_row", ("name", DisplayName), ("id", Identity.Value), ("state", ObservationText(text)));

    /// <summary>Shows only the focused record's permitted detail and labels retained evidence by its observation time.</summary>
    internal string Inspect(SystemMapObservationText text)
    {
        if (Identity.Kind == SemanticMapRecordKind.System)
            return text("ui.map.inspect_system", ("name", DisplayName));

        string location = Position is { } position
            ? text("ui.map.inspect_position", ("system", SystemName), ("x", position.Position.X.Units), ("y", position.Position.Y.Units))
            : text("ui.map.inspect_no_position");
        string detail = text("ui.map.inspect_record", ("name", DisplayName), ("id", ShipId?.Value ?? Identity.Value),
            ("state", ObservationText(text)), ("position", location));
        if (ObservedAt is { } observed && Observation is SensorObservationState.Stale or SensorObservationState.ConfirmedMissing)
            detail += "\n" + text("ui.map.inspect_observed", ("time", new SimulationDuration(observed.Milliseconds)));
        if (CargoQuantity is { } quantity)
            detail += "\n" + text("ui.map.inspect_cargo_quantity", ("quantity", quantity));
        return detail;
    }

    /// <summary>Names observed absence without inferring why or when the record became absent.</summary>
    private string ObservationText(SystemMapObservationText text) => text(Observation switch
    {
        SensorObservationState.Stale => "ui.observation.stale",
        SensorObservationState.ConfirmedMissing => "ui.observation.confirmed_missing",
        _ => "ui.observation.current",
    });
}

internal static class SemanticMapProjection
{
    /// <summary>Groups public navigation records and permitted entity observations from the same world snapshot.</summary>
    internal static IReadOnlyList<SemanticMapGroup> Capture(GamePresentationWorldSnapshot world, CultureInfo culture,
        SystemMapObservationText text, Func<QualifiedContentKey, string> contentName)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(contentName);

        var comparer = StringComparer.Create(culture, ignoreCase: false);
        var systemNames = world.Systems.ToDictionary(system => system.Id, system => system.Name);
        string unlocated = text("ui.map.record_unlocated");
        var records = new List<SemanticMapRecord>();

        foreach (GameSystemSnapshot system in world.Systems)
            records.Add(new(new(SemanticMapRecordKind.System, system.Id.Value), system.Id, system.Name, null,
                system.Name, null, null, null, null));
        foreach (ConnectorEndpointSnapshot endpoint in world.ConnectorEndpoints)
            records.Add(Record(SemanticMapRecordKind.Connector, endpoint.Id.Value, endpoint.Position,
                text("ui.map.record_connector_name", ("id", endpoint.Id.Value))));
        foreach (GameObservedShipSnapshot ship in world.Ships)
            records.Add(Record(SemanticMapRecordKind.Ship, ship.EntityId.Value, ship.Position,
                text("ui.map.record_ship_name", ("id", ship.Id.Value)), SensorObservationState.Live, shipId: ship.Id));
        foreach (ObservedStationSnapshot station in world.Stations)
            records.Add(Record(SemanticMapRecordKind.Station, station.View.EntityId.Value, station.View.Position,
                station.View.Name, station.State, station.View.ObservedAt));
        foreach (ObservedSensorDeployableSnapshot deployable in world.Deployables)
            records.Add(Record(SemanticMapRecordKind.Deployable, deployable.View.EntityId.Value, deployable.View.Position,
                contentName(deployable.View.DefinitionKey), deployable.State, deployable.View.ObservedAt));
        foreach (CargoObjectView cargo in world.CargoObjects)
            records.Add(Record(SemanticMapRecordKind.Cargo, cargo.EntityId.Value, cargo.Position,
                contentName(cargo.DefinitionKey), SensorObservationState.Live, cargoQuantity: cargo.Quantity));

        return Array.AsReadOnly(records.GroupBy(record => (record.System, record.SystemName, record.Identity.Kind))
            .Select(group => new SemanticMapGroup(group.Key.System, group.Key.SystemName, group.Key.Kind,
                KindName(group.Key.Kind, text), Array.AsReadOnly(group.OrderBy(record => record.DisplayName, comparer)
                    .ThenBy(record => record.Identity.Value).ToArray())))
            .OrderBy(group => group.SystemName, comparer).ThenBy(group => group.System?.Value)
            .ThenBy(group => group.KindName, comparer).ThenBy(group => group.Kind)
            .ToArray());

        SemanticMapRecord Record(SemanticMapRecordKind kind, ulong identity, SystemPosition? position, string name,
            SensorObservationState? state = null, SimulationTime? observedAt = null, ShipId? shipId = null,
            Quantity? cargoQuantity = null) => new(new(kind, identity), position?.SystemId,
                position is { } placed ? systemNames[placed.SystemId] : unlocated, position, name, state,
                observedAt, shipId, cargoQuantity);
    }

    /// <summary>Provides a sortable localized title for each semantic record type.</summary>
    private static string KindName(SemanticMapRecordKind kind, SystemMapObservationText text) => text(kind switch
    {
        SemanticMapRecordKind.System => "ui.map.record_systems",
        SemanticMapRecordKind.Ship => "ui.map.ships",
        SemanticMapRecordKind.Station => "ui.map.record_stations",
        SemanticMapRecordKind.Deployable => "ui.map.record_deployables",
        SemanticMapRecordKind.Cargo => "ui.map.cargo",
        SemanticMapRecordKind.Connector => "ui.map.record_connectors",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    });
}
