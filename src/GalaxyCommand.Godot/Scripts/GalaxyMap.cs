using GalaxyCommand.Client;
using GalaxyCommand.Content;
using GalaxyCommand.Simulation;
using Godot;
using System.Globalization;

namespace GalaxyCommand.GodotClient;

/// <summary>
/// Canvas that renders validated static topology alongside
/// immutable observer-safe presentation snapshots. Camera, view context, and
/// selection remain local presentation state and never enter the session.
/// </summary>
public partial class GalaxyMap : Control
{
	private const float SystemHitRadius = 18.0f;
	private const float ShipHitRadius = 14.0f;
	private const float ShipGlyphRadius = 6.0f;
	private const float RecordHitRadius = 12.0f;
	private const float MinimumZoom = 0.25f;
	private const float MaximumZoom = 4.0f;
	private readonly SortedSet<ShipId> _selectedShipIds = new(
		Comparer<ShipId>.Create((first, second) =>
			first.Value.CompareTo(second.Value)));
	private readonly SortedSet<SemanticMapIdentity> _selectedInspectionIds = new(
		Comparer<SemanticMapIdentity>.Create((first, second) =>
		{
			int byValue = first.Value.CompareTo(second.Value);
			return byValue != 0 ? byValue : first.Kind.CompareTo(second.Kind);
		}));
	private readonly Dictionary<SystemId, Vector2> _galaxyLayout = [];
	private IReadOnlyDictionary<QualifiedContentKey, string> _contentNames = new Dictionary<QualifiedContentKey, string>();
	private readonly Dictionary<string, Color> _mapInk = new(StringComparer.Ordinal);
	private AccessibilityPalette? _accessibilityPalette;
	private Color _mapBackground = new("071521");
	private Color _systemFill = new("153146");
	private Color _mapFocus = Colors.White;
	private float _mapTextScale = 1f;
	private GamePresentationWorldSnapshot? _snapshot;
	private SystemId? _systemContext;
	private Vector2 _galaxyCamera;
	private (decimal X, decimal Y) _systemCamera;
	private float _galaxyZoom = 1.0f;
	private double _systemZoom = 1.0;
	private bool _isPanning;
	private bool _showObservationOverlay;
	private bool _showSensorCoverageOverlay;
	private bool _placingDeployable;
	private bool _showPointingReticle;
	private SystemPosition? _deploymentPosition;
	private Vector2 _lastPointerPosition;
	private MapScale _scale = MapScale.Galaxy;

	public event Action? SelectionChanged;
	public event Action? ViewChanged;
	public event Action<SystemPosition, OrderPlacement>? DestinationRequested;
	public event Action<EntityId>? CargoSelected;
	internal event Action<SystemPosition>? DeploymentPositionRequested;
	public EntityId? SelectedCargoId { get; private set; }

	public IReadOnlyList<ShipId> SelectedShipIds => _selectedShipIds.ToArray();

	public ShipId? FocusedShipId { get; private set; }

	internal SemanticMapIdentity? FocusedInspectionId { get; private set; }

	internal IReadOnlyList<SemanticMapIdentity> SelectedInspectionIds => _selectedInspectionIds.ToArray();

	internal SystemId? ActiveSystemId => _scale == MapScale.System ? _systemContext : null;

	internal int ActiveSensorCoverageCount => ActiveSystemId is { } system && _snapshot is { } snapshot
		? snapshot.SensorCoverage.Count(circle => circle.Center.SystemId == system) : 0;

	internal SystemPosition? PointingPosition => ActiveSystemId is { } system && Size.X > 0 && Size.Y > 0
		? new SystemPosition(system, SystemPositionAt(Size / 2)) : null;

	internal void ShowPointingReticle(bool visible)
	{
		_showPointingReticle = visible;
		QueueRedraw();
	}

	internal void PanPointingReticle(Vector2 screenDelta) => PanBy(-screenDelta);

	internal void ZoomPointingReticle(float factor) => ZoomAt(Size / 2, factor);

	/// <summary>Nudges from the displayed whole coordinate so ties in the camera transform cannot skip a unit.</summary>
	internal void NudgePointingReticle(Vector2 direction)
	{
		if (PointingPosition is not { } point) return;
		_systemCamera = (point.Position.X.Units + (decimal)direction.X,
			-(decimal)point.Position.Y.Units + (decimal)direction.Y);
		QueueRedraw();
	}

	/// <summary>Shows the current local draft point and routes left clicks to placement while the draft is active.</summary>
	internal void SetDeploymentPlacement(bool active, SystemPosition? position)
	{
		if (_placingDeployable == active && _deploymentPosition == position) return;
		_placingDeployable = active;
		_deploymentPosition = position;
		QueueRedraw();
	}

	/// <summary>Changes only the optional canvas cues for permitted observation records.</summary>
	internal void SetObservationOverlay(bool enabled)
	{
		_showObservationOverlay = enabled;
		QueueRedraw();
	}

	internal void SetSensorCoverageOverlay(bool enabled)
	{
		_showSensorCoverageOverlay = enabled;
		QueueRedraw();
	}

	/// <summary>Synchronizes only a live covered cargo highlight, independently of focused ship and command targets.</summary>
	public void SetCargoSelection(EntityId? id)
	{
		SelectedCargoId = id is { } selected && _snapshot?.CargoObjects.Any(cargo => cargo.EntityId == selected) == true ? id : null;
		QueueRedraw();
	}

	/// <summary>Routes native inspection through the same focus path as the canvas without submitting a command.</summary>
	internal void SelectInspectionFromList(SemanticMapIdentity identity)
	{
		if (identity.Kind == SemanticMapRecordKind.System)
		{
			OpenSystem(new(identity.Value));
			return;
		}

		if (!TryGetInspectionPosition(identity, out SystemPosition? position)) return;
		if (position is { } placed)
		{
			_systemContext = placed.SystemId;
			_scale = MapScale.System;
		}

		SelectInspection(identity, extend: false);
		if (position is not null) Recenter();
	}

	/// <summary>Opens a declared system without changing selected entities or ordering gameplay.</summary>
	internal void OpenSystem(SystemId system)
	{
		if (_snapshot?.Systems.Any(candidate => candidate.Id == system) != true) return;
		_systemContext = system;
		_scale = MapScale.System;
		Recenter();
		ViewChanged?.Invoke();
	}

	/// <summary>Formats the current map context without recasing the system name.</summary>
	public string ViewDescription => _scale == MapScale.Galaxy
		? UiLocalization.Text("ui.map.view_galaxy")
		: UiLocalization.Text("ui.map.view_system", ("system", CurrentSystem()?.Name ?? UiLocalization.Text("ui.map.unavailable")));

	/// <summary>Supplies map guidance to the native header so it participates in layout with the buttons.</summary>
	public string NavigationHint => _scale == MapScale.Galaxy
		? UiLocalization.Text("ui.map.galaxy_navigation_hint")
		: UiLocalization.Text("ui.map.system_navigation_hint", ("system", CurrentSystem()?.Name ?? UiLocalization.Text("ui.map.unavailable")));

	public override void _Ready()
	{
		Resized += QueueRedraw;
	}

	/// <summary>
	/// Accepts the validated presentation-only layout after scenario loading.
	/// It deliberately receives no mutable simulation domain or save data.
	/// </summary>
	public void ConfigureGalaxyLayout(IEnumerable<StaticGalaxyLayoutEntry>? layout,
		IReadOnlyDictionary<QualifiedContentKey, string>? contentNames = null)
	{
		_galaxyLayout.Clear();
		if (contentNames is not null) _contentNames = contentNames;
		_scale = layout is null ? MapScale.System : MapScale.Galaxy;
		foreach (StaticGalaxyLayoutEntry entry in layout ?? [])
		{
			_galaxyLayout.Add(entry.SystemId, new Vector2((float)entry.X, (float)entry.Y));
		}

		QueueRedraw();
	}

	/// <summary>
	/// Refreshes the canvas from one immutable presentation capture and removes
	/// selections that the facade could no longer resolve for this observer.
	/// </summary>
	public void Display(GamePresentationSnapshot presentation)
	{
		ArgumentNullException.ThrowIfNull(presentation);
		_snapshot = presentation.World;
		if (SelectedCargoId is { } cargo && !_snapshot.CargoObjects.Any(view => view.EntityId == cargo)) SelectedCargoId = null;
		foreach (ShipId unresolved in presentation.Selection.UnresolvedShipIds)
		{
			_selectedShipIds.Remove(unresolved);
		}

		if (FocusedShipId is not { } focused || !_selectedShipIds.Contains(focused))
		{
			FocusedShipId = _selectedShipIds.Count == 0 ? null : _selectedShipIds.Min;
		}

		IReadOnlyList<EntityId> unresolvedEntities = presentation.EntitySelection.UnresolvedEntityIds;
		_selectedInspectionIds.RemoveWhere(identity => identity.IsEntity
			? unresolvedEntities.Contains(new EntityId(identity.Value)) : !TryGetInspectionPosition(identity, out _));
		if (FocusedInspectionId is { } inspection && !_selectedInspectionIds.Contains(inspection))
			FocusedInspectionId = null;

		if (_systemContext is null || !_snapshot.Systems.Any(system => system.Id == _systemContext))
		{
			_systemContext = _snapshot.Systems.Count == 0
				? null
				: _snapshot.Systems[0].Id;
		}

		QueueRedraw();
	}

	/// <summary>Returns to the complete declared public topology view.</summary>
	public void ShowGalaxy()
	{
		if (_scale == MapScale.Galaxy)
		{
			return;
		}

		_scale = MapScale.Galaxy;
		ViewChanged?.Invoke();
		QueueRedraw();
	}

	/// <summary>
	/// Restores the active view's initial local framing without submitting a
	/// command or making the camera follow later motion automatically.
	/// </summary>
	public void Recenter()
	{
		if (_scale == MapScale.Galaxy)
		{
			_galaxyCamera = Vector2.Zero;
		}
		else
		{
			_systemCamera = FocusedInspectionId is { } identity
				&& TryGetInspectionPosition(identity, out SystemPosition? location)
				&& location is { } position && position.SystemId == _systemContext
				? (position.Position.X.Units, -(decimal)position.Position.Y.Units)
				: default;
		}

		QueueRedraw();
	}

	/// <summary>Frames flight motion without changing inspection, command selection, or view callbacks.</summary>
	internal void CenterFlightCamera(SystemPosition position)
	{
		_scale = MapScale.System;
		_systemContext = position.SystemId;
		_systemCamera = (position.Position.X.Units, -(decimal)position.Position.Y.Units);
		QueueRedraw();
	}

	// Godot declares this override parameter as `event`; preserving that external
	// metadata name is required by CA1725 even though it needs C# escaping.
	/// <summary>Routes selection and movement through separate pointer buttons while retaining local zoom and pan.</summary>
	public override void _GuiInput(InputEvent @event)
	{
		if (_snapshot is null)
		{
			return;
		}

		if (@event is InputEventMouseMotion motion && _isPanning)
		{
			PanBy(motion.Position - _lastPointerPosition);
			_lastPointerPosition = motion.Position;
			AcceptEvent();
			return;
		}

		if (@event is not InputEventMouseButton mouse)
		{
			return;
		}

		if (mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
		{
			ZoomAt(mouse.Position, mouse.ButtonIndex == MouseButton.WheelUp ? 1.2f : 1 / 1.2f);
			AcceptEvent();
			return;
		}

		if (mouse.ButtonIndex == MouseButton.Middle)
		{
			_isPanning = mouse.Pressed;
			_lastPointerPosition = mouse.Position;
			AcceptEvent();
			return;
		}

		if (!mouse.Pressed)
		{
			return;
		}

		if (mouse.ButtonIndex == MouseButton.Right)
		{
			if (_scale == MapScale.System) RequestMoveAt(mouse);
			return;
		}

		if (mouse.ButtonIndex != MouseButton.Left)
		{
			return;
		}

		if (_scale == MapScale.Galaxy)
		{
			OpenSystemAt(mouse.Position);
			return;
		}

		if (_placingDeployable && ActiveSystemId is { } placementSystem)
		{
			DeploymentPositionRequested?.Invoke(new(placementSystem, SystemPositionAt(mouse.Position)));
			AcceptEvent();
			return;
		}

		SelectAt(mouse);
	}

	/// <summary>Recolors the canvas and its overlays without changing map coordinates or hit targets.</summary>
	internal void ApplyAccessibilityPalette(AccessibilityPalette palette, float textScale)
	{
		_accessibilityPalette = palette;
		_mapBackground = palette.Surface(palette.MapBackground);
		_systemFill = palette.Surface(new Color("153146"));
		_mapFocus = palette.Focus(_mapBackground);
		_mapTextScale = textScale;
		_mapInk.Clear();
		QueueRedraw();
	}

	/// <summary>Retains computed palette entries for per-frame canvas rendering.</summary>
	private Color MapInk(string hex)
	{
		if (!_mapInk.TryGetValue(hex, out Color color))
		{
			color = new Color(hex);
			color = _accessibilityPalette?.Ink(color, _mapBackground) ?? color;
			_mapInk.Add(hex, color);
		}
		return color;
	}

	private int MapFont(int baseline) => Mathf.RoundToInt(baseline * _mapTextScale);

	public override void _Draw()
	{
		if (_snapshot is null)
		{
			return;
		}

		DrawRect(new Rect2(Vector2.Zero, Size), _mapBackground);
		if (_scale == MapScale.Galaxy)
		{
			DrawGalaxy();
		}
		else
		{
			DrawSystem();
			if (_showPointingReticle) DrawPointingReticle();
		}
	}

	private void DrawPointingReticle()
	{
		Vector2 center = Size / 2;
		Vector2 x = new(13, 0);
		Vector2 y = new(0, 13);
		DrawCircle(center, 9, _mapBackground);
		DrawLine(center - x, center + x, _mapBackground, 5, true);
		DrawLine(center - y, center + y, _mapBackground, 5, true);
		DrawLine(center - x, center + x, _mapFocus, 2, true);
		DrawLine(center - y, center + y, _mapFocus, 2, true);
	}

	/// <summary>Draws public static topology; the native header owns navigation text and its layout.</summary>
	private void DrawGalaxy()
	{
		foreach (TransitConnectionSnapshot connection in _snapshot!.TransitConnections.OrderBy(connection => connection.Id.Value))
		{
			ConnectorEndpointSnapshot? source = _snapshot.ConnectorEndpoints.FirstOrDefault(endpoint => endpoint.Id == connection.SourceEndpointId);
			ConnectorEndpointSnapshot? destination = _snapshot.ConnectorEndpoints.FirstOrDefault(endpoint => endpoint.Id == connection.DestinationEndpointId);
			if (source is null || destination is null
				|| !_galaxyLayout.TryGetValue(source.Position.SystemId, out Vector2 start)
				|| !_galaxyLayout.TryGetValue(destination.Position.SystemId, out Vector2 end))
			{
				continue;
			}

			DrawLine(ToGalaxyView(start), ToGalaxyView(end), MapInk("375a6d"), 1.5f, true);
		}

		foreach (GameSystemSnapshot system in _snapshot.Systems.OrderBy(system => system.Id.Value))
		{
			if (!_galaxyLayout.TryGetValue(system.Id, out Vector2 position))
			{
				continue;
			}

			Vector2 view = ToGalaxyView(position);
			DrawCircle(view, SystemHitRadius, _systemFill);
			DrawArc(view, SystemHitRadius, 0, Mathf.Tau, 32, MapInk("70c7e8"), 1.5f, true);
			DrawString(ThemeDB.FallbackFont, view + new Vector2(24, 5), system.Name, fontSize: MapFont(13), modulate: MapInk("d8e6ef"));
		}
	}

	/// <summary>Draws permitted contacts and records only when the selected system still resolves.</summary>
	private void DrawSystem()
	{
		GameSystemSnapshot? system = CurrentSystem();
		if (system is null)
		{
			return;
		}

		if (_showSensorCoverageOverlay) DrawSensorCoverage(system.Id);
		DrawSystemAxes();
		foreach (ConnectorEndpointSnapshot endpoint in _snapshot!.ConnectorEndpoints.Where(endpoint => endpoint.Position.SystemId == system.Id).OrderBy(endpoint => endpoint.Id.Value))
		{
			Vector2 position = ToSystemView(endpoint.Position.Position);
			DrawRect(new Rect2(position - new Vector2(6, 6), new Vector2(12, 12)), MapInk("b77ad9"));
			DrawInspectionOutline(new(SemanticMapRecordKind.Connector, endpoint.Id.Value), position);
			DrawString(ThemeDB.FallbackFont, position + new Vector2(10, -8), UiLocalization.Text("ui.map.connector_marker", ("id", endpoint.Id.Value.ToString(CultureInfo.InvariantCulture))), fontSize: MapFont(11), modulate: MapInk("d9b9ef"));
		}

		foreach (ObservedSensorDeployableSnapshot observation in _snapshot.Deployables.Where(item => item.View.Position.SystemId == system.Id))
		{
			SensorDeployableViewSnapshot view = observation.View;
			Vector2 position = ToSystemView(view.Position.Position);
			DrawObservationMarker(new(SemanticMapRecordKind.Deployable, view.EntityId.Value), observation.State, position);
			string stateKey = observation.State switch
			{
				SensorObservationState.Live => "ui.observation.current",
				SensorObservationState.Stale => "ui.observation.stale",
				_ => "ui.observation.confirmed_missing",
			};
			string label = UiLocalization.Text("ui.map.deployable_marker", ("id", view.EntityId.Value),
				("name", UiLocalization.ContentName(view.DefinitionKey, _contentNames)),
				("state", UiLocalization.Text(stateKey)), ("observed", new SimulationDuration(view.ObservedAt.Milliseconds)));
			DrawString(ThemeDB.FallbackFont, position + new Vector2(10, -8), label,
				fontSize: MapFont(11), modulate: MapInk("668ca5"));
		}

		foreach (ObservedStationSnapshot station in _snapshot.Stations.Where(item => item.View.Position.SystemId == system.Id))
		{
			Vector2 position = ToSystemView(station.View.Position.Position);
			DrawObservationMarker(new(SemanticMapRecordKind.Station, station.View.EntityId.Value), station.State, position);
		}

		foreach (SystemMapStationObservationLabel label in SystemMapStationObservationLabels.Capture(_snapshot.Stations, system.Id, UiLocalization.Text))
		{
			Vector2 position = ToSystemView(label.Position.Position);
			DrawString(ThemeDB.FallbackFont, position + new Vector2(10, -8), label.Text,
				fontSize: MapFont(11), modulate: MapInk("668ca5"));
		}

		foreach (CargoObjectView cargo in _snapshot.CargoObjects.Where(item => item.Position.SystemId == system.Id))
		{
			Vector2 position = ToSystemView(cargo.Position.Position);
			DrawPolyline([position + new Vector2(0, -6), position + new Vector2(6, 0), position + new Vector2(0, 6), position + new Vector2(-6, 0), position + new Vector2(0, -6)], MapInk("91ddb3"), 2, true);
			var identity = new SemanticMapIdentity(SemanticMapRecordKind.Cargo, cargo.EntityId.Value);
			if (SelectedCargoId == cargo.EntityId && !_selectedInspectionIds.Contains(identity))
				DrawRect(new Rect2(position - new Vector2(10, 10), new Vector2(20, 20)), _mapFocus, false, 2);
			DrawInspectionOutline(identity, position);
			DrawString(ThemeDB.FallbackFont, position + new Vector2(10, 12), UiLocalization.Text("ui.map.cargo_marker", ("object", cargo.EntityId.Value.ToString(CultureInfo.InvariantCulture))), fontSize: MapFont(12), modulate: MapInk("91ddb3"));
		}

		foreach (GameObservedShipSnapshot ship in _snapshot.Ships.Where(ship => ship.Position?.SystemId == system.Id))
		{
			if (ship.Position is not { } systemPosition)
			{
				continue;
			}

			Vector2 position = ToSystemView(systemPosition.Position);
			if (ShouldDrawRoute(ship.OwnedDetail?.CurrentOrder)
				&& ship.OwnedDetail!.CurrentOrder!.Destination is NavigationDestination.Position destination
				&& destination.Value.SystemId == system.Id)
			{
				Vector2 target = ToSystemView(destination.Value.Position);
				DrawLine(position, target, MapInk("375a6d"), 1.0f, true);
				DrawCircle(target, 4.0f, MapInk("70c7e8"), false, 1.5f, true);
			}

			if (_selectedShipIds.Contains(ship.Id))
			{
				DrawArc(position, 12.0f, 0, Mathf.Tau, 32, MapInk("70c7e8"), 2.0f, true);
			}
			DrawInspectionOutline(new(SemanticMapRecordKind.Ship, ship.EntityId.Value), position);

			SystemMapShipTriangle triangle = SystemMapShipGlyph.CreateTriangle(
				ship.Heading,
				ShipGlyphRadius);
			DrawColoredPolygon(
				[
					position + ToGodotVector(triangle.Tip),
					position + ToGodotVector(triangle.FirstBase),
					position + ToGodotVector(triangle.SecondBase),
				],
				MapInk("f5c86b"));
			DrawString(ThemeDB.FallbackFont, position + new Vector2(10, 5), UiLocalization.Text("ui.map.ship_marker", ("id", ship.Id.Value.ToString(CultureInfo.InvariantCulture))), fontSize: MapFont(12), modulate: MapInk("d8bb78"));
		}

		DrawDeploymentPosition(system.Id);
	}

	/// <summary>Marks the chosen draft point when it is inside the current canvas.</summary>
	private void DrawDeploymentPosition(SystemId system)
	{
		if (!_placingDeployable || _deploymentPosition is not { } position || position.SystemId != system) return;
		Vector2 point = ToSystemView(position.Position);
		if (!new Rect2(Vector2.Zero, Size).HasPoint(point)) return;
		DrawArc(point, 10.0f, 0, Mathf.Tau, 24, _mapFocus, 2.0f, true);
		DrawLine(point - new Vector2(14, 0), point + new Vector2(14, 0), _mapFocus, 2.0f, true);
		DrawLine(point - new Vector2(0, 14), point + new Vector2(0, 14), _mapFocus, 2.0f, true);
	}

	/// <summary>Differentiates retained observation states by fill and shape, independently of color.</summary>
	private void DrawObservationMarker(SemanticMapIdentity identity, SensorObservationState state, Vector2 position)
	{
		Color marker = MapInk("9ed2eb");
		if (_showObservationOverlay) DrawObservationOverlay(position, state, marker);
		Vector2 extent = new(5, 5);
		bool isCurrent = state == SensorObservationState.Live;
		float outlineWidth = isCurrent ? -1.0f : 2.0f;
		if (state == SensorObservationState.ConfirmedMissing)
		{
			DrawLine(position - extent, position + extent, marker, 2.0f, true);
			DrawLine(position + new Vector2(-5, 5), position + new Vector2(5, -5), marker, 2.0f, true);
		}
		else if (identity.Kind == SemanticMapRecordKind.Station)
		{
			DrawRect(new Rect2(position - extent, extent * 2), marker, isCurrent, outlineWidth);
		}
		else
		{
			DrawCircle(position, 5.0f, marker, isCurrent, outlineWidth, true);
		}

		DrawInspectionOutline(identity, position);
	}

	/// <summary>Highlights the disclosed state around its existing marker while leaving the hit target unchanged.</summary>
	private void DrawObservationOverlay(Vector2 position, SensorObservationState state, Color ink)
	{
		const float radius = 9.0f;
		switch (state)
		{
			case SensorObservationState.Live:
				DrawArc(position, radius, 0, Mathf.Tau, 32, ink, 1.5f, true);
				break;
			case SensorObservationState.Stale:
				DrawArc(position, radius, Mathf.Pi * 0.15f, Mathf.Pi * 0.85f, 16, ink, 1.5f, true);
				DrawArc(position, radius, Mathf.Pi * 1.15f, Mathf.Pi * 1.85f, 16, ink, 1.5f, true);
				break;
			case SensorObservationState.ConfirmedMissing:
				Vector2 downward = new(8, 8);
				Vector2 upward = new(8, -8);
				DrawLine(position - downward, position + downward, ink, 2.0f, true);
				DrawLine(position - upward, position + upward, ink, 2.0f, true);
				break;
		}
	}

	/// <summary>Distinguishes the focused entity from other included inspection records without a color-only indicator.</summary>
	private void DrawInspectionOutline(SemanticMapIdentity identity, Vector2 position)
	{
		if (!_selectedInspectionIds.Contains(identity)) return;
		Vector2 extent = FocusedInspectionId == identity ? new(15, 15) : new(10, 10);
		DrawRect(new Rect2(position - extent, extent * 2), _mapFocus, false, 2.0f);
	}

	private void DrawSystemAxes()
	{
		Vector2 origin = ToSystemView(new SpatialPosition(new SpatialCoordinate(0), new SpatialCoordinate(0)));
		DrawLine(new Vector2(origin.X, 90), new Vector2(origin.X, Size.Y - 100), MapInk("153146"), 1.0f);
		DrawLine(new Vector2(30, origin.Y), new Vector2(Size.X - 30, origin.Y), MapInk("153146"), 1.0f);
	}

	private void OpenSystemAt(Vector2 pointer)
	{
		GameSystemSnapshot? hit = _snapshot!.Systems.OrderBy(system => system.Id.Value).FirstOrDefault(system => _galaxyLayout.TryGetValue(system.Id, out Vector2 position) && ToGalaxyView(position).DistanceTo(pointer) <= SystemHitRadius);
		if (hit is null)
		{
			return;
		}

		OpenSystem(hit.Id);
		AcceptEvent();
	}

	/// <summary>Selects a permitted record at the pointer while preserving the established cargo and ship hit priority.</summary>
	private void SelectAt(InputEventMouseButton mouse)
	{
		GameSystemSnapshot? system = CurrentSystem();
		if (system is null)
		{
			return;
		}

		CargoObjectView? cargo = _snapshot!.CargoObjects.Where(view => view.Position.SystemId == system.Id).OrderBy(view => view.EntityId.Value)
			.FirstOrDefault(view => ToSystemView(view.Position.Position).DistanceTo(mouse.Position) <= RecordHitRadius);
		if (cargo is not null)
		{
			SelectInspection(new(SemanticMapRecordKind.Cargo, cargo.EntityId.Value), mouse.ShiftPressed);
			AcceptEvent();
			return;
		}

		GameObservedShipSnapshot? hit = _snapshot!.Ships.Where(ship => ship.Position?.SystemId == system.Id).OrderBy(ship => ship.Id.Value).FirstOrDefault(ship => ship.Position is { } position && ToSystemView(position.Position).DistanceTo(mouse.Position) <= ShipHitRadius);
		if (hit is not null)
		{
			SelectInspection(new(SemanticMapRecordKind.Ship, hit.EntityId.Value), mouse.ShiftPressed);
			AcceptEvent();
			return;
		}

		if (FindPersistentRecordAt(system.Id, mouse.Position) is { } record)
		{
			SelectInspection(record, mouse.ShiftPressed);
			AcceptEvent();
		}
	}

	/// <summary>Hit-tests retained observations and public connectors using the same positions used for drawing.</summary>
	private SemanticMapIdentity? FindPersistentRecordAt(SystemId system, Vector2 pointer)
	{
		var stations = _snapshot!.Stations.Select(observation =>
			(Identity: new SemanticMapIdentity(SemanticMapRecordKind.Station, observation.View.EntityId.Value), observation.View.Position));
		var deployables = _snapshot.Deployables.Select(observation =>
			(Identity: new SemanticMapIdentity(SemanticMapRecordKind.Deployable, observation.View.EntityId.Value), observation.View.Position));
		var connectors = _snapshot.ConnectorEndpoints.Select(endpoint =>
			(Identity: new SemanticMapIdentity(SemanticMapRecordKind.Connector, endpoint.Id.Value), endpoint.Position));
		return stations.Concat(deployables).Concat(connectors)
			.Where(record => record.Position.SystemId == system)
			.Select(record => (record.Identity, Distance: ToSystemView(record.Position.Position).DistanceTo(pointer)))
			.Where(record => record.Distance <= RecordHitRadius)
			.OrderBy(record => record.Distance).ThenBy(record => record.Identity.Value).ThenBy(record => record.Identity.Kind)
			.Select(record => (SemanticMapIdentity?)record.Identity)
			.FirstOrDefault();
	}

	/// <summary>Resolves generic inspection from the current immutable frame, including ships in transit without positions.</summary>
	private bool TryGetInspectionPosition(SemanticMapIdentity identity, out SystemPosition? position)
	{
		position = null;
		if (_snapshot is null) return false;
		if (identity.Kind == SemanticMapRecordKind.Ship)
		{
			GameObservedShipSnapshot? ship = _snapshot.Ships.FirstOrDefault(item => item.EntityId.Value == identity.Value);
			position = ship?.Position;
			return ship is not null;
		}

		position = identity.Kind switch
		{
			SemanticMapRecordKind.Cargo => _snapshot.CargoObjects.FirstOrDefault(item => item.EntityId.Value == identity.Value)?.Position,
			SemanticMapRecordKind.Station => _snapshot.Stations.FirstOrDefault(item => item.View.EntityId.Value == identity.Value)?.View.Position,
			SemanticMapRecordKind.Deployable => _snapshot.Deployables.FirstOrDefault(item => item.View.EntityId.Value == identity.Value)?.View.Position,
			SemanticMapRecordKind.Connector => _snapshot.ConnectorEndpoints.FirstOrDefault(item => item.Id.Value == identity.Value)?.Position,
			_ => null,
		};
		return position is not null;
	}

	/// <summary>Keeps generic inspection local while translating ship and cargo input to their existing dedicated command controls.</summary>
	private void SelectInspection(SemanticMapIdentity identity, bool extend)
	{
		if (!extend) _selectedInspectionIds.Clear();
		if (extend && _selectedInspectionIds.Remove(identity))
		{
			if (FocusedInspectionId == identity)
				FocusedInspectionId = _selectedInspectionIds.Count == 0 ? null : _selectedInspectionIds.Min;
		}
		else
		{
			_selectedInspectionIds.Add(identity);
			FocusedInspectionId = identity;
		}

		if (identity.Kind == SemanticMapRecordKind.Ship
			&& _snapshot?.Ships.FirstOrDefault(item => item.EntityId.Value == identity.Value) is { } ship)
		{
			if (extend) ToggleSelection(ship.Id);
			else SelectOnly(ship.Id);
		}

		if (FocusedInspectionId is { Kind: SemanticMapRecordKind.Cargo } cargo) CargoSelected?.Invoke(new(cargo.Value));
		SelectionChanged?.Invoke();
		QueueRedraw();
	}

	/// <summary>Requests movement at the clicked position without hit-testing or changing the current selection.</summary>
	private void RequestMoveAt(InputEventMouseButton mouse)
	{
		GameSystemSnapshot? system = CurrentSystem();
		if (system is null) return;

		if (FocusedShipId is not null)
		{
			DestinationRequested?.Invoke(
				new SystemPosition(system.Id, SystemPositionAt(mouse.Position)),
				mouse.ShiftPressed ? OrderPlacement.Append : OrderPlacement.ReplaceAll);
			AcceptEvent();
		}
	}

	private SpatialPosition SystemPositionAt(Vector2 pointer) => SystemMapCoordinateTransform.ScreenToSystemPosition(
		pointer.X, pointer.Y, Size.X, Size.Y, _systemCamera.X, _systemCamera.Y, _systemZoom);

	/// <summary>Applies screen-space motion in the active camera's coordinate scale.</summary>
	private void PanBy(Vector2 screenDelta)
	{
		if (_scale == MapScale.Galaxy)
		{
			_galaxyCamera -= screenDelta / _galaxyZoom;
		}
		else
		{
			_systemCamera.X -= (decimal)(screenDelta.X / _systemZoom);
			_systemCamera.Y -= (decimal)(screenDelta.Y / _systemZoom);
		}

		QueueRedraw();
	}

	/// <summary>Keeps the unrounded position under the pointer fixed as zoom changes.</summary>
	private void ZoomAt(Vector2 pointer, float factor)
	{
		if (_scale == MapScale.Galaxy)
		{
			Vector2 worldBefore = FromGalaxyView(pointer);
			_galaxyZoom = Mathf.Clamp(_galaxyZoom * factor, MinimumZoom, MaximumZoom);
			_galaxyCamera = worldBefore - ((pointer - (Size / 2)) / _galaxyZoom);
		}
		else
		{
			var (oldX, oldY) = SystemMapCoordinateTransform.ScreenToMapOffset(pointer.X, pointer.Y, Size.X, Size.Y, _systemZoom);
			_systemZoom = Math.Clamp(_systemZoom * factor, MinimumZoom, MaximumZoom);
			var (newX, newY) = SystemMapCoordinateTransform.ScreenToMapOffset(pointer.X, pointer.Y, Size.X, Size.Y, _systemZoom);
			_systemCamera.X += oldX - newX;
			_systemCamera.Y += oldY - newY;
		}

		QueueRedraw();
	}

	private GameSystemSnapshot? CurrentSystem() => _systemContext is { } context
		? _snapshot?.Systems.FirstOrDefault(system => system.Id == context)
		: null;

	private Vector2 ToGalaxyView(Vector2 position) => (Size / 2) + ((position - _galaxyCamera) * _galaxyZoom);

	private Vector2 FromGalaxyView(Vector2 position) => _galaxyCamera + ((position - (Size / 2)) / _galaxyZoom);

	private Vector2 ToSystemView(SpatialPosition position)
	{
		var (x, y) = SystemScreenOffset(position);
		return new((float)(Size.X / 2d + x), (float)(Size.Y / 2d + y));
	}

	private (double X, double Y) SystemScreenOffset(SpatialPosition position) =>
		SystemMapCoordinateTransform.SystemToScreenOffset(position, _systemCamera.X, _systemCamera.Y, _systemZoom);

	private static Vector2 ToGodotVector(System.Numerics.Vector2 vector) => new(vector.X, vector.Y);

	private static bool ShouldDrawRoute(ShipOrderSnapshot? order) => order?.Status is ShipOrderStatus.Active or ShipOrderStatus.Waiting;

	private void SelectOnly(ShipId shipId)
	{
		_selectedShipIds.Clear();
		_selectedShipIds.Add(shipId);
		FocusedShipId = shipId;
	}

	private void ToggleSelection(ShipId shipId)
	{
		if (_selectedShipIds.Remove(shipId))
		{
			if (FocusedShipId == shipId)
			{
				FocusedShipId = _selectedShipIds.Count == 0 ? null : _selectedShipIds.Min;
			}

			return;
		}

		_selectedShipIds.Add(shipId);
		FocusedShipId = shipId;
	}

	private enum MapScale
	{
		Galaxy,
		System,
	}
}
