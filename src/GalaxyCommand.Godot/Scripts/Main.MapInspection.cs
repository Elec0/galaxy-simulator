using GalaxyCommand.Client;
using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
    private Tree _mapRecords = null!;
    private Label _mapAnnouncement = null!;
    private CheckButton _observationOverlay = null!;
    private Label _observationOverlayLegend = null!;
    private CheckButton _sensorCoverageOverlay = null!;
    private Label _sensorCoverageSummary = null!;
    private bool _updatingMapTree;
    private bool _inspectionUnavailable;
    private SystemId? _mapNavigationFocus;
    private SystemId? _lastInspectedSystem;
    private SemanticMapRecord? _lastInspectedRecord;
    private SemanticMapIdentity? _mapKeyboardFallback;
    private (SystemId? System, SemanticMapIdentity Identity)[] _mapRowLayout = [];
    private readonly List<SemanticMapIdentity> _mapRowOrder = [];
    private readonly Dictionary<SemanticMapIdentity, TreeItem> _mapItems = [];
    private readonly Dictionary<(SystemId? System, SemanticMapRecordKind? Kind), TreeItem> _mapGroups = [];
    private static readonly SystemMapObservationText MapText = UiLocalization.Text;

    private void ConfigureMapInspection(VBoxContainer content)
    {
        AddCargoLabel(content, "ui.map.region");
        _mapRecords = new Tree
        {
            Name = "MapRecords",
            HideRoot = true,
            FocusMode = Control.FocusModeEnum.All,
            CustomMinimumSize = new Vector2(0, 188),
            AccessibilityName = UiLocalization.Text("ui.map.region"),
        };
        AddCargoFocusStyle(_mapRecords);
        _mapRecords.ItemSelected += InspectMapTreeItem;
        _mapRecords.ItemActivated += InspectMapTreeItem;
        content.AddChild(_mapRecords);

        _observationOverlay = new CheckButton { Name = "ObservationOverlay" };
        _observationOverlay.Toggled += enabled =>
        {
            _map.SetObservationOverlay(enabled);
            RefreshObservationOverlayLegend();
        };
        content.AddChild(_observationOverlay);
        _observationOverlayLegend = new Label
        {
            Name = "ObservationOverlayLegend",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
        };
        content.AddChild(_observationOverlayLegend);

        _sensorCoverageOverlay = new CheckButton { Name = "SensorCoverageOverlay", ButtonPressed = true };
        _map.SetSensorCoverageOverlay(_sensorCoverageOverlay.ButtonPressed);
        _sensorCoverageOverlay.Toggled += enabled =>
        {
            _map.SetSensorCoverageOverlay(enabled);
            RefreshSensorCoverageSummary();
        };
        content.AddChild(_sensorCoverageOverlay);
        _sensorCoverageSummary = new Label
        {
            Name = "SensorCoverageSummary",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
        };
        content.AddChild(_sensorCoverageSummary);
        LocalizeMapOverlays();

        _mapAnnouncement = new Label
        {
            Name = "MapAnnouncement",
            AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        content.AddChild(_mapAnnouncement);
        ConfigureManualFlightShipAction(content);
        ConfigureContactAction(content);
        if (!AccessibilityServer.IsSupported() && DisplayServer.GetName() != "headless")
            GD.PrintErr("The platform accessibility bridge is unavailable for the semantic map.");
    }

    private void LocalizeMapOverlays()
    {
        _observationOverlay.Text = UiLocalization.Text("ui.map.overlay.observations");
        _observationOverlay.AccessibilityDescription = UiLocalization.Text("ui.map.overlay.description");
        _observationOverlayLegend.Text = UiLocalization.Text("ui.map.overlay.legend");
        _sensorCoverageOverlay.Text = UiLocalization.Text("ui.map.coverage.toggle");
        _sensorCoverageOverlay.AccessibilityDescription = UiLocalization.Text("ui.map.coverage.description");
        RefreshSensorCoverageSummary();
    }

    private void RefreshObservationOverlayLegend() =>
        _observationOverlayLegend.Visible = _observationOverlay.ButtonPressed && _map.ActiveSystemId is not null;

    /// <summary>Reports the same system-local source count that the enabled canvas consumes.</summary>
    private void RefreshSensorCoverageSummary()
    {
        _sensorCoverageSummary.Visible = _sensorCoverageOverlay.ButtonPressed && _map.ActiveSystemId is not null;
        if (_sensorCoverageSummary.Visible)
            _sensorCoverageSummary.Text = UiLocalization.Text("ui.map.coverage.summary", ("count", _map.ActiveSensorCoverageCount));
    }

    /// <summary>Routes native keyboard, controller, and pointer selection through the same local map focus.</summary>
    private void InspectMapTreeItem()
    {
        if (_updatingMapTree || _mapRecords.GetSelected() is not { } selected) return;
        Variant metadata = selected.GetMetadata(0);
        if (metadata.VariantType != Variant.Type.Int) return;

        _mapKeyboardFallback = null;
        _inspectionUnavailable = false;
        SemanticMapIdentity identity = _mapRowOrder[metadata.AsInt32()];
        if (identity.Kind == SemanticMapRecordKind.System)
            _mapNavigationFocus = new SystemId(identity.Value);
        _map.SelectInspectionFromList(identity);
    }

    /// <summary>Refreshes the inspector and native tree from one permitted world view.</summary>
    private void RefreshMapInspection()
    {
        IReadOnlyList<SemanticMapGroup> groups = SemanticMapProjection.Capture(
            _presentation.World, UiLocalization.Culture, MapText, CargoName);
        var records = groups.SelectMany(group => group.Records).ToDictionary(record => record.Identity);
        SystemId? system = _map.ActiveSystemId;
        RefreshObservationOverlayLegend();
        RefreshSensorCoverageSummary();
        SemanticMapIdentity? focus = _map.FocusedInspectionId;
        bool lost = _lastInspectedRecord is { } prior && !records.ContainsKey(prior.Identity);
        if (focus is not null || system != _lastInspectedSystem) _inspectionUnavailable = false;
        if (lost)
        {
            _inspectionUnavailable = true;
            AnnounceMap(UiLocalization.Text("ui.map.inspect_unavailable", ("name", _lastInspectedRecord!.DisplayName)));
        }

        SystemId? navigationFocus = _mapNavigationFocus ?? (focus is null ? system : null);
        SemanticMapIdentity? visibleFocus = navigationFocus is { } active
            ? new SemanticMapIdentity(SemanticMapRecordKind.System, active.Value) : focus;
        SemanticMapRecord? inspected = !_inspectionUnavailable && visibleFocus is { } id
            ? records.GetValueOrDefault(id) : null;
        if (inspected is not null && (_lastInspectedRecord?.Identity != inspected.Identity
            || _lastInspectedRecord.Observation != inspected.Observation))
        {
            AnnounceMap(UiLocalization.Text("ui.map.inspect_announced", ("record", inspected.RowText(MapText))));
        }

        _inspector.Text = inspected?.ShipId is not null
            && _presentation.EntitySelection.Focused is GamePresentationEntity.Ship { View: var ship }
                ? DescribeInspector(ship, inspected.SystemName)
                : inspected?.Inspect(MapText) ?? UiLocalization.Text("ui.map.inspect_choose");
        int selectedCount = _map.SelectedInspectionIds.Count;
        if (selectedCount > 1)
            _inspector.Text += "\n" + UiLocalization.Text("ui.map.inspect_selected", ("count", selectedCount));

        SynchronizeMapTree(groups, inspected?.Identity, lost);
        _lastInspectedRecord = inspected;
        _lastInspectedSystem = system;
        RefreshContactInspection();
    }

    /// <summary>Retains native rows during state changes and moves keyboard focus by identity after structural changes.</summary>
    private void SynchronizeMapTree(IReadOnlyList<SemanticMapGroup> groups, SemanticMapIdentity? selected, bool lost)
    {
        var layout = groups.SelectMany(group => group.Records.Select(record => (group.System, record.Identity))).ToArray();
        int priorIndex = _lastInspectedRecord is { } prior ? _mapRowOrder.IndexOf(prior.Identity) : -1;
        _updatingMapTree = true;
        try
        {
            if (!_mapRowLayout.SequenceEqual(layout))
            {
                BuildMapTree(groups);
                _mapRowLayout = layout;
            }

            foreach (SemanticMapGroup group in groups)
            {
                SetMapRowText(_mapGroups[(group.System, null)], group.SystemName);
                if (group.Kind != SemanticMapRecordKind.System)
                    SetMapRowText(_mapGroups[(group.System, group.Kind)], group.KindName);
                foreach (SemanticMapRecord record in group.Records)
                {
                    string text = record.Identity.Kind == SemanticMapRecordKind.System
                        ? record.DisplayName : record.RowText(MapText);
                    SetMapRowText(_mapItems[record.Identity], text);
                }
            }

            if (lost && _mapRecords.HasFocus() && _mapRowOrder.Count > 0)
                _mapKeyboardFallback = _mapRowOrder[Math.Clamp(priorIndex, 0, _mapRowOrder.Count - 1)];
            else if (selected is not null)
                _mapKeyboardFallback = null;

            if ((selected ?? _mapKeyboardFallback) is { } focus && _mapItems.TryGetValue(focus, out TreeItem? item))
            {
                if (_mapRecords.GetSelected() == item) return;
                for (TreeItem? parent = item.GetParent(); parent is not null; parent = parent.GetParent())
                    parent.Collapsed = false;
                item.Select(0);
                _mapRecords.ScrollToItem(item);
            }
            else if (_mapRecords.GetSelected() is not null)
                _mapRecords.DeselectAll();
        }
        finally { _updatingMapTree = false; }
    }

    /// <summary>Rebuilds only changing groups and restores the user's expanded or collapsed branches.</summary>
    private void BuildMapTree(IReadOnlyList<SemanticMapGroup> groups)
    {
        var collapsed = _mapGroups.Where(pair => pair.Value.Collapsed).Select(pair => pair.Key).ToHashSet();
        _mapRecords.Clear();
        _mapItems.Clear();
        _mapGroups.Clear();
        _mapRowOrder.Clear();
        TreeItem root = _mapRecords.CreateItem();

        foreach (var system in groups.GroupBy(group => group.System))
        {
            TreeItem systemItem = _mapRecords.CreateItem(root);
            _mapGroups.Add((system.Key, null), systemItem);
            SemanticMapRecord? systemRecord = system.FirstOrDefault(group => group.Kind == SemanticMapRecordKind.System)?.Records[0];
            if (systemRecord is not null) RegisterMapRow(systemItem, systemRecord.Identity);
            else systemItem.SetSelectable(0, false);

            foreach (SemanticMapGroup group in system.Where(group => group.Kind != SemanticMapRecordKind.System))
            {
                TreeItem kind = _mapRecords.CreateItem(systemItem);
                kind.SetSelectable(0, false);
                _mapGroups.Add((system.Key, group.Kind), kind);
                foreach (SemanticMapRecord record in group.Records)
                    RegisterMapRow(_mapRecords.CreateItem(kind), record.Identity);
                kind.Collapsed = collapsed.Contains((system.Key, group.Kind));
            }

            systemItem.Collapsed = collapsed.Contains((system.Key, null));
        }
    }

    private void RegisterMapRow(TreeItem item, SemanticMapIdentity identity)
    {
        item.SetAutowrapMode(0, TextServer.AutowrapMode.WordSmart);
        item.SetMetadata(0, _mapRowOrder.Count);
        _mapRowOrder.Add(identity);
        _mapItems.Add(identity, item);
    }

    private static void SetMapRowText(TreeItem item, string text)
    {
        if (item.GetText(0) != text) item.SetText(0, text);
    }

    private void AnnounceMap(string message)
    {
        if (_mapAnnouncement.Text != message) _mapAnnouncement.Text = message;
    }
}
