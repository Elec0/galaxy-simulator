using GalaxyCommand.Client;
using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
    private readonly DeployableInspectorState _deployableInspector = new();
    private readonly List<(Control Control, string Key)> _deployableLabels = [];
    private IReadOnlyList<DeployableCargoItemSnapshot> _deployableItemRows = [];
    private Label _deployableActor = null!;
    private OptionButton _deployableItems = null!;
    private OptionButton _deployableOrderPlacement = null!;
    private Button _beginDeployment = null!;
    private Button _pickupDeployable = null!;
    private VBoxContainer _deploymentDraft = null!;
    private LineEdit _deploymentX = null!;
    private LineEdit _deploymentY = null!;
    private Label _deploymentPoint = null!;
    private Button _confirmDeployment = null!;
    private Button _cancelDeployment = null!;
    private Label _deployableStatus = null!;
    private string? _deployableStatusKey;

    /// <summary>Adds native inspector controls with one queue choice shared by deploy and pickup.</summary>
    private void ConfigureDeployableControls(VBoxContainer content)
    {
        var panel = new VBoxContainer { Name = "DeployableControls", AccessibilityRegion = true };
        content.AddChild(panel);
        _deployableLabels.Add((panel, "ui.deployable.heading"));
        _deployableLabels.Add((AddCargoLabel(panel, "ui.deployable.heading"), "ui.deployable.heading"));
        _deployableActor = AddCargoLabel(panel, "ui.deployable.choose_ship");

        _deployableItems = new OptionButton { Name = "DeployableItems", FitToLongestItem = false };
        _deployableOrderPlacement = new OptionButton { Name = "DeployableOrderPlacement", FitToLongestItem = false };
        _deployableItems.ItemSelected += _ => RefreshDeployableControls();
        _deployableOrderPlacement.AddItem(UiLocalization.Text("ui.cargo.replace"), (int)OrderPlacement.ReplaceAll);
        _deployableOrderPlacement.AddItem(UiLocalization.Text("ui.cargo.append"), (int)OrderPlacement.Append);
        _deployableOrderPlacement.Select(0);
        foreach (OptionButton picker in new[] { _deployableItems, _deployableOrderPlacement })
        {
            picker.FocusMode = Control.FocusModeEnum.All;
            AddCargoFocusStyle(picker);
            panel.AddChild(picker);
        }
        _deployableLabels.Add((_deployableItems, "ui.deployable.items"));
        _deployableLabels.Add((_deployableOrderPlacement, "ui.deployable.order_placement"));

        _beginDeployment = AddDeployableButton(panel, "BeginDeployment", "ui.deployable.begin", BeginDeployment);
        _pickupDeployable = AddDeployableButton(panel, "PickupDeployable", "ui.deployable.pickup", PickupDeployable);
        _deploymentDraft = new VBoxContainer { Visible = false };
        panel.AddChild(_deploymentDraft);
        _deploymentX = AddDeploymentCoordinate("DeploymentX", "ui.deployable.x");
        _deploymentY = AddDeploymentCoordinate("DeploymentY", "ui.deployable.y");
        _deploymentPoint = AddCargoLabel(_deploymentDraft, "ui.deployable.choose_position");
        _chooseDeploymentOnMap = AddDeployableButton(_deploymentDraft, "ChooseDeploymentOnMap",
            "ui.map.choose_on_map", () => BeginMapPointing(_chooseDeploymentOnMap, placingDeployable: true));
        _confirmDeployment = AddDeployableButton(_deploymentDraft, "ConfirmDeployment", "ui.deployable.confirm", ConfirmDeployment);
        _cancelDeployment = AddDeployableButton(_deploymentDraft, "CancelDeployment", "ui.deployable.cancel", CancelDeployment);
        _deployableStatus = new Label
        {
            Name = "DeploymentStatus",
            AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        panel.AddChild(_deployableStatus);
        _map.DeploymentPositionRequested += SetDeploymentMapPosition;
        LocalizeDeployableControls();
    }

    private Button AddDeployableButton(VBoxContainer content, string name, string key, Action action)
    {
        Button button = AddCargoButton(content, key, action);
        button.Name = name;
        _deployableLabels.Add((button, key));
        return button;
    }

    private LineEdit AddDeploymentCoordinate(string name, string labelKey)
    {
        _deployableLabels.Add((AddCargoLabel(_deploymentDraft, labelKey), labelKey));
        var field = new LineEdit { Name = name };
        AddCargoFocusStyle(field);
        field.TextChanged += _ => UpdateDeploymentCoordinates();
        _deploymentDraft.AddChild(field);
        _deployableLabels.Add((field, labelKey));
        return field;
    }

    /// <summary>Relabels existing controls without replacing focus, draft text, or the selected cargo instance.</summary>
    private void LocalizeDeployableControls()
    {
        foreach ((Control control, string key) in _deployableLabels)
        {
            string text = UiLocalization.Text(key);
            if (control is Label label) label.Text = text;
            if (control is Button button && control is not OptionButton) button.Text = text;
            control.AccessibilityName = text;
        }
        _deployableOrderPlacement.SetItemText(0, UiLocalization.Text("ui.cargo.replace"));
        _deployableOrderPlacement.SetItemText(1, UiLocalization.Text("ui.cargo.append"));
        for (int i = 0; i < _deployableItemRows.Count; i++)
            _deployableItems.SetItemText(i, DescribeDeployableItem(_deployableItemRows[i]));
    }

    private string DescribeDeployableItem(DeployableCargoItemSnapshot item) => UiLocalization.Text("ui.deployable.item",
        ("name", CargoName(item.DefinitionKey)), ("id", Id(item.ItemId.Value)));

    private OrderPlacement DeployablePlacement => (OrderPlacement)_deployableOrderPlacement.GetSelectedId();

    private ItemInstanceId? SelectedDeployableItem => _deployableItems.Selected >= 0 && _deployableItems.Selected < _deployableItemRows.Count
        ? _deployableItemRows[_deployableItems.Selected].ItemId : null;

    private EntityId? InspectedDeployable => _lastInspectedRecord?.Identity is { Kind: SemanticMapRecordKind.Deployable } inspected
        && _presentation.EntitySelection.Focused is GamePresentationEntity.Deployable { State: SensorObservationState.Live } target
        && target.EntityId.Value == inspected.Value ? target.EntityId : null;

    /// <summary>Updates command affordances from the same permitted capture as the map inspector.</summary>
    private void RefreshDeployableControls()
    {
        Control? focus = GetViewport().GuiGetFocusOwner();
        DeployableActionPresentationSnapshot? actions = _presentation.DeployableActions;
        if (_deployableInspector.Refresh(actions, _map.ActiveSystemId)) _deployableStatusKey = "ui.deployable.draft_unavailable";
        RefreshDeployableItems(actions?.AvailableItems ?? []);

        _deployableActor.Text = actions is null ? UiLocalization.Text("ui.deployable.choose_ship")
            : UiLocalization.Text("ui.deployable.acting_ship", ("ship", Id(actions.ShipId.Value)));
        bool placing = _deployableInspector.IsPlacing;
        _deployableItems.Disabled = _deployableItemRows.Count == 0 || placing;
        _deployableOrderPlacement.Disabled = actions is null;
        _beginDeployment.Disabled = SelectedDeployableItem is null || placing;
        _pickupDeployable.Disabled = !_deployableInspector.CanPickup(InspectedDeployable);
        _deploymentDraft.Visible = placing;
        RefreshDeploymentPoint();

        string status = _deployableStatusKey is { } key ? UiLocalization.Text(key) : "";
        _deployableStatus.Visible = status.Length > 0;
        if (_deployableStatus.Text != status) _deployableStatus.Text = status;
        if ((focus == _deploymentX || focus == _deploymentY || focus == _chooseDeploymentOnMap
            || focus == _confirmDeployment || focus == _cancelDeployment
            || focus == _pickupDeployable || focus == _beginDeployment || focus == _deployableItems || focus == _deployableOrderPlacement)
            && !CanRestoreFocus(focus))
        {
            RestoreSurfaceFocus(placing ? _deploymentX : _beginDeployment);
        }
    }

    /// <summary>Keeps row identity through cargo refreshes and avoids resetting the native picker on each frame.</summary>
    private void RefreshDeployableItems(IReadOnlyList<DeployableCargoItemSnapshot> items)
    {
        if (_deployableItemRows.SequenceEqual(items)) return;
        ItemInstanceId? selected = SelectedDeployableItem;
        _deployableItemRows = items;
        _deployableItems.Clear();
        int nextIndex = 0;
        for (int i = 0; i < items.Count; i++)
        {
            _deployableItems.AddItem(DescribeDeployableItem(items[i]));
            if (items[i].ItemId == selected) nextIndex = i;
        }
        if (items.Count > 0) _deployableItems.Select(nextIndex);
    }

    /// <summary>Opens the acting ship's system and starts a local draft without issuing a command.</summary>
    private void BeginDeployment()
    {
        RefreshPresentation();
        if (_presentation.DeployableActions is not { } actions || SelectedDeployableItem is not { } item) return;
        if (_map.ActiveSystemId != actions.SystemId) _map.OpenSystem(actions.SystemId);
        if (!_deployableInspector.Begin(item)) return;

        _deploymentX.Clear();
        _deploymentY.Clear();
        _deployableStatusKey = null;
        RefreshDeployableControls();
        _deploymentX.GrabFocus();
    }

    /// <summary>Reflects a pointer-selected point in the same fields used for exact keyboard entry.</summary>
    private void SetDeploymentMapPosition(SystemPosition position)
    {
        if (!_deployableInspector.SetMapPosition(position)) return;
        _deploymentX.Text = position.Position.X.Units.ToString(UiLocalization.Culture);
        _deploymentY.Text = position.Position.Y.Units.ToString(UiLocalization.Culture);
        RefreshDeploymentPoint();
    }

    private void UpdateDeploymentCoordinates()
    {
        _deployableInspector.SetCoordinates(_deploymentX.Text, _deploymentY.Text, UiLocalization.Culture);
        RefreshDeploymentPoint();
    }

    /// <summary>Enables confirmation only for a valid point and keeps the local map cue in sync with both input paths.</summary>
    private void RefreshDeploymentPoint()
    {
        SystemPosition? point = _deployableInspector.Position;
        _map.SetDeploymentPlacement(_deployableInspector.IsPlacing, point);
        _confirmDeployment.Disabled = point is null;
        bool hasBothCoordinates = !string.IsNullOrWhiteSpace(_deploymentX.Text) && !string.IsNullOrWhiteSpace(_deploymentY.Text);
        _deploymentPoint.Text = point is { Position: var position }
            ? UiLocalization.Text("ui.deployable.chosen_position", ("x", position.X.Units), ("y", position.Y.Units))
            : UiLocalization.Text(hasBothCoordinates ? "ui.deployable.invalid_position" : "ui.deployable.choose_position");
    }

    /// <summary>Rechecks the draft after refreshing permitted state, then captures one deploy command.</summary>
    private void ConfirmDeployment()
    {
        RefreshPresentation();
        if (_deployableInspector.Confirm(DeployablePlacement) is not { } command) return;
        EnqueueDeployable(command, "ui.deployable.deploy_queued");
    }

    /// <summary>Rechecks the current inspected target and captures one pickup command through the same input path.</summary>
    private void PickupDeployable()
    {
        RefreshPresentation();
        if (_deployableInspector.Pickup(InspectedDeployable, DeployablePlacement) is not { } command) return;
        EnqueueDeployable(command, "ui.deployable.pickup_queued");
    }

    private void EnqueueDeployable(GameplayCommand command, string statusKey)
    {
        _input.EnqueueGameplay(_player, command);
        _deployableStatusKey = statusKey;
        _commandStatus = (statusKey, []);
        RefreshPresentation();
    }

    private void CancelDeployment()
    {
        _deployableInspector.Cancel();
        _deployableStatusKey = "ui.deployable.draft_cancelled";
        RefreshDeployableControls();
    }
}
