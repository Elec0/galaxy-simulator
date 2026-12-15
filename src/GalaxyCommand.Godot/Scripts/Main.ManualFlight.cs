using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
    private Button _takeManualFlight = null!;
    private HFlowContainer _manualFlightPanel = null!;
    private Label _manualFlightStatus = null!;
    private Label _manualFlightNotice = null!;
    private Button _manualFlightMode = null!;
    private Button _manualCruise = null!;
    private CheckButton _followManualFlight = null!;
    private Button _releaseManualFlight = null!;
    private (ShipId Ship, ManualFlightMode Mode)? _manualFlightEngagement;
    private ManualFlightLoss? _lastManualFlightLoss;
    private ManualFlightLoss? _framedManualFlightLoss;
    private ManualFlightBoundaryStop? _lastManualFlightBoundaryStop;
    private ManualFlightInput _heldManualFlightKeys;
    private bool _manualFlightClearRequested;

    private void ConfigureManualFlightShipAction(VBoxContainer content)
    {
        _takeManualFlight = AddCargoButton(content, "ui.flight.take", RequestManualFlight);
        _takeManualFlight.Name = "TakeManualFlightControl";
        _takeManualFlight.Hide();
    }

    /// <summary>Builds flight controls beside the map controls so inspecting another ship leaves them available.</summary>
    private void ConfigureManualFlight()
    {
        var header = GetNode<VBoxContainer>("Interface/Header/Content");
        _manualFlightPanel = new HFlowContainer { Name = "ManualFlightPanel", Visible = false, AccessibilityRegion = true };
        _manualFlightPanel.AddThemeConstantOverride("h_separation", 8);
        header.AddChild(_manualFlightPanel);
        _manualFlightStatus = new Label { Name = "ManualFlightStatus" };
        _manualFlightPanel.AddChild(_manualFlightStatus);
        _manualFlightMode = AddCargoButton(_manualFlightPanel, "ui.flight.use_throttle", ToggleManualFlightMode);
        _manualFlightMode.Name = "ManualFlightMode";
        _manualCruise = AddCargoButton(_manualFlightPanel, "ui.flight.cruise.arm", RequestManualCruiseToggle);
        _manualCruise.Name = "ToggleManualCruise";
        _followManualFlight = new CheckButton { Name = "FollowManualFlightShip", ButtonPressed = true };
        AddCargoFocusStyle(_followManualFlight);
        _followManualFlight.Toggled += _ => RefreshPresentation();
        _manualFlightPanel.AddChild(_followManualFlight);
        _releaseManualFlight = AddCargoButton(_manualFlightPanel, "ui.flight.release", RequestManualFlightRelease);
        _releaseManualFlight.Name = "ReleaseManualFlightControl";

        _manualFlightNotice = new Label
        {
            Name = "ManualFlightNotice",
            Visible = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Assertive,
        };
        header.AddChild(_manualFlightNotice);

        // Only loading a checkpoint can begin a session with manual control already active.
        if (_session.ManualFlight is not null) _pacing.Pause();
        SynchronizeManualFlightBoundary();
    }

    /// <summary>Captures the focused owned ship without changing flight control until the session accepts it.</summary>
    private void RequestManualFlight()
    {
        if (_presentation.Selection.FocusedShip is { OwnedDetail: not null } focus
            && focus.Id != _session.ManualFlight?.ShipId)
            _input.EnqueueGameplay(_player, new TakeManualFlightControlCommand(focus.Id));
    }

    private void RequestManualFlightRelease()
    {
        if (_session.ManualFlight is { } flight)
            _input.EnqueueGameplay(_player, new ReleaseManualFlightControlCommand(flight.ShipId));
    }

    private void ToggleManualFlightMode()
    {
        if (_session.ManualFlight is { } flight)
            _input.EnqueueGameplay(_player, new SetManualFlightModeCommand(flight.ShipId,
                flight.Mode == ManualFlightMode.Throttle ? ManualFlightMode.Momentary : ManualFlightMode.Throttle));
    }

    /// <summary>Queues the cruise toggle for the ship piloted when the action was triggered.</summary>
    private void RequestManualCruiseToggle()
    {
        if (_session.ManualFlight is { } flight)
            _input.EnqueueGameplay(_player, new ToggleManualCruiseCommand(flight.ShipId));
    }

    /// <summary>Captures physical keyboard edges for the observed ship, leaving native text entry to its focused control.</summary>
    private bool CaptureManualFlightKey(InputEvent input)
    {
        if (input is not InputEventKey key || _session.ManualFlight is not { } flight
            || GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit)
            return false;

        Key physicalKey = key.PhysicalKeycode == Key.None ? key.Keycode : key.PhysicalKeycode;
        if (physicalKey == Key.C && !key.CtrlPressed && !key.MetaPressed && !key.AltPressed && !key.ShiftPressed)
        {
            GetViewport().SetInputAsHandled();
            if (key.Pressed && !key.Echo) RequestManualCruiseToggle();
            return true;
        }

        ManualFlightInput control = physicalKey switch
        {
            Key.W => ManualFlightInput.Forward,
            Key.S => ManualFlightInput.ReverseOrBrake,
            Key.A => ManualFlightInput.TurnLeft,
            Key.D => ManualFlightInput.TurnRight,
            Key.Q => ManualFlightInput.StrafeLeft,
            Key.E => ManualFlightInput.StrafeRight,
            Key.X when flight.Mode == ManualFlightMode.Throttle => ManualFlightInput.FullStop,
            _ => ManualFlightInput.None,
        };
        if (control == ManualFlightInput.None) return false;

        GetViewport().SetInputAsHandled();
        if (!key.Echo) _input.EnqueueManualFlightKey(flight.ShipId, control, key.Pressed);
        return true;
    }

    /// <summary>Applies only new key edges for the same ship at the next healthy simulation boundary.</summary>
    private void ApplyManualFlightKey(ShipId capturedShip, ManualFlightInput key, bool pressed)
    {
        if (_session.ManualFlight is not { } flight || flight.ShipId != capturedShip
            || _pacing.IsPaused || _mapPointing is not null || ManualFlightModalBlocksInput)
            return;

        ManualFlightInput updated = pressed ? _heldManualFlightKeys | key : _heldManualFlightKeys & ~key;
        if (updated == _heldManualFlightKeys) return;
        var command = new SetManualFlightInputCommand(flight.ShipId, updated);
        GameplayCommandRecord record = _session.SubmitCommand(_player, command);
        if (record.Result.Status == CommandResultStatus.Accepted)
        {
            _heldManualFlightKeys = updated;
            SynchronizeManualFlightBoundary();
        }
    }

    /// <summary>Clears momentary input at a completed boundary while keeping the throttle target authoritative.</summary>
    private void ClearManualFlightKeys()
    {
        if (_heldManualFlightKeys != ManualFlightInput.None && _session.ManualFlight is { } flight)
            _session.SubmitCommand(_player, new SetManualFlightInputCommand(flight.ShipId, ManualFlightInput.None));
        _heldManualFlightKeys = ManualFlightInput.None;
    }

    /// <summary>Reconciles client-only pacing and held input before another simulation step can advance.</summary>
    private void SynchronizeManualFlightBoundary()
    {
        (ShipId, ManualFlightMode)? engagement = _session.ManualFlight is { } flight ? (flight.ShipId, flight.Mode) : null;
        if (_manualFlightEngagement != engagement)
        {
            bool startingFlight = _manualFlightEngagement is null && engagement is not null;
            if (startingFlight) _followManualFlight.SetPressedNoSignal(true);
            _manualFlightEngagement = engagement;
            _heldManualFlightKeys = ManualFlightInput.None;
            _pacing.SetManualFlightActive(engagement is not null);
        }

        ManualFlightLoss? loss = _session.LastManualFlightLoss;
        if (loss != _lastManualFlightLoss)
        {
            _lastManualFlightLoss = loss;
            if (loss is not null) _pacing.Pause();
        }

        ManualFlightBoundaryStop? boundaryStop = _session.LastManualFlightBoundaryStop;
        if (!ReferenceEquals(boundaryStop, _lastManualFlightBoundaryStop))
        {
            _lastManualFlightBoundaryStop = boundaryStop;
            if (boundaryStop is not null)
            {
                // Authority has already stopped the ship. A later key press must begin fresh input.
                _heldManualFlightKeys = ManualFlightInput.None;
                _pacing.Pause();
            }
        }

        bool focusedText = GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit;
        if (_manualFlightClearRequested || _pacing.IsPaused || _mapPointing is not null || ManualFlightModalBlocksInput
            || focusedText && !PendingInputPredatesSessionMenu)
            ClearManualFlightKeys();
        _manualFlightClearRequested = false;
    }

    /// <summary>Uses the observer-scoped ship view for the independent flight panel and camera target.</summary>
    private void RefreshManualFlightPanel()
    {
        ManualFlightSnapshot? flight = _session.ManualFlight;
        Control? focusedControl = GetViewport().GuiGetFocusOwner();
        bool focusFromFlightPanel = focusedControl is not null && _manualFlightPanel.IsAncestorOf(focusedControl);
        bool focusFromTakeAction = _takeManualFlight.HasFocus();
        _manualFlightPanel.Visible = flight is not null;
        _manualFlightPanel.AccessibilityName = UiLocalization.Text("ui.flight.panel");
        _followManualFlight.Text = UiLocalization.Text("ui.flight.follow");
        SetFlightButtonLabel(_releaseManualFlight, "ui.flight.release");

        bool following = flight is not null && _followManualFlight.ButtonPressed;
        GetNode<Button>("Interface/Header/Content/ViewControls/Galaxy").Disabled = following;
        _takeManualFlight.Visible = _presentation.Selection.FocusedShip is
            { Position: not null, OwnedDetail: { Control.TemporaryOverride: null } } selected
            && selected.Id != flight?.ShipId;
        SetFlightButtonLabel(_takeManualFlight, flight is null ? "ui.flight.take" : "ui.flight.switch");
        if (flight is not null && focusFromTakeAction && !_takeManualFlight.Visible) _releaseManualFlight.GrabFocus();
        if (flight is null && focusFromFlightPanel) RestoreSurfaceFocus(_takeManualFlight.Visible ? _takeManualFlight : _mapRecords);

        if (flight is not null)
        {
            bool throttle = flight.Mode == ManualFlightMode.Throttle;
            SetFlightButtonLabel(_manualFlightMode, throttle ? "ui.flight.use_momentary" : "ui.flight.use_throttle");
            RefreshManualCruise(flight.CruiseState);
            _manualFlightStatus.Text = throttle
                ? UiLocalization.Text("ui.flight.status_throttle", ("ship", flight.ShipId.Value),
                    ("speed", ((flight.TargetVelocityMillimetersPerSecond ?? 0) / 1000m).ToString("0.###", UiLocalization.Culture)))
                : UiLocalization.Text("ui.flight.status_momentary", ("ship", flight.ShipId.Value));
            _manualFlightStatus.TooltipText = _manualFlightStatus.AccessibilityDescription =
                UiLocalization.Text(throttle ? "ui.flight.keys_throttle" : "ui.flight.keys_momentary");
            if (following && _mapPointing is null && FindFlightShipPosition(flight.ShipId) is { } position)
                _map.CenterFlightCamera(position);
        }

        bool showBoundaryStop = _lastManualFlightBoundaryStop is { } boundary
            && flight?.ShipId == boundary.ShipId && _pacing.IsPaused;
        _manualFlightNotice.Visible = _lastManualFlightLoss is not null || showBoundaryStop;
        if (_lastManualFlightLoss is { } loss)
        {
            string reasonKey = loss.Reason switch
            {
                "controlled-ship-destroyed" => "ui.flight.lost_destroyed",
                "controlled-ship-removed" => "ui.flight.lost_removed",
                _ => "ui.flight.lost_ineligible",
            };
            _manualFlightNotice.Text = UiLocalization.Text(reasonKey, ("ship", loss.ShipId.Value));
        }
        else if (showBoundaryStop)
            _manualFlightNotice.Text = UiLocalization.Text("ui.flight.coordinate_limit", ("ship", flight!.ShipId.Value));

        if (_framedManualFlightLoss != _lastManualFlightLoss && _lastManualFlightLoss is { } newLoss)
            _map.CenterFlightCamera(FindFlightShipPosition(newLoss.ShipId) ?? newLoss.LastPosition);
        _framedManualFlightLoss = _lastManualFlightLoss;
    }

    /// <summary>Shows the authoritative cruise phase and the control available in that phase.</summary>
    private void RefreshManualCruise(ManualCruiseState state)
    {
        string phase = state switch
        {
            ManualCruiseState.Armed => "armed",
            ManualCruiseState.Cruising => "active",
            ManualCruiseState.Dropout => "dropout",
            _ => "arm",
        };
        _manualCruise.Disabled = state == ManualCruiseState.Dropout;
        SetFlightButtonLabel(_manualCruise, $"ui.flight.cruise.{phase}");
        _manualCruise.TooltipText = _manualCruise.AccessibilityDescription =
            UiLocalization.Text($"ui.flight.cruise.{phase}_help");
    }

    private SystemPosition? FindFlightShipPosition(ShipId ship) =>
        _presentation.World.Ships.FirstOrDefault(candidate => candidate.Id == ship)?.Position;

    private static void SetFlightButtonLabel(Button button, string key) =>
        button.Text = button.AccessibilityName = UiLocalization.Text(key);
}
