using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
    private const float PointingDeadZone = 0.2f;
    private const float PointingPanSpeed = 240f;
    private const float PointingZoomSpeed = 2f;
    private Button _moveOnMap = null!;
    private Button _chooseDeploymentOnMap = null!;
    private OptionButton _movePlacement = null!;
    private (Control Opener, SystemId System, ShipId Ship, bool Deploy, OrderPlacement Placement)? _mapPointing;
    private Vector2 _pointingPan;
    private float _pointingZoom;

    private void ConfigureMapPointing()
    {
        var controls = GetNode<Container>("Interface/Header/Content/ViewControls");
        _moveOnMap = controls.GetNode<Button>("MoveOnMap");
        _movePlacement = controls.GetNode<OptionButton>("MovePlacement");
        _movePlacement.AddItem("", (int)OrderPlacement.ReplaceAll);
        _movePlacement.AddItem("", (int)OrderPlacement.Append);
        _movePlacement.Select(0);
        _moveOnMap.Pressed += () => BeginMapPointing(_moveOnMap, placingDeployable: false);
    }

    private void LocalizeMapPointing()
    {
        _moveOnMap.Text = UiLocalization.Text("ui.map.move_on_map");
        _movePlacement.AccessibilityName = UiLocalization.Text("ui.map.move_placement");
        _movePlacement.SetItemText(0, UiLocalization.Text("ui.cargo.replace"));
        _movePlacement.SetItemText(1, UiLocalization.Text("ui.cargo.append"));
    }

    /// <summary>Captures the intended action while leaving simulation and native selection alone.</summary>
    private void BeginMapPointing(Control opener, bool placingDeployable)
    {
        if (_map.ActiveSystemId is not { } system || _map.FocusedShipId is not { } ship
            || _deployableInspector.IsPlacing != placingDeployable || CrossSurfaceModalVisible()) return;

        _mapPointing = (opener, system, ship, placingDeployable, (OrderPlacement)_movePlacement.GetSelectedId());
        _map.ShowPointingReticle(true);
        RefreshMapPointing();
    }

    /// <summary>Clears held inputs before returning control to the native entry surface.</summary>
    private void EndMapPointing(bool restoreFocus = true)
    {
        if (_mapPointing is not { } pointing) return;
        _mapPointing = null;
        _pointingPan = Vector2.Zero;
        _pointingZoom = 0f;
        _map.ShowPointingReticle(false);
        _navigationHint.Text = _map.NavigationHint;
        if (restoreFocus) RestoreSurfaceFocus(pointing.Opener);
    }

    /// <summary>Discards stale contexts and uses the same rounded point for feedback and selection.</summary>
    private void RefreshMapPointing()
    {
        bool systemView = _map.ActiveSystemId is not null;
        _moveOnMap.Visible = _movePlacement.Visible = systemView;
        _moveOnMap.Disabled = _movePlacement.Disabled = _map.FocusedShipId is null || _deployableInspector.IsPlacing;
        if (_mapPointing is { } pointing)
        {
            bool modal = CrossSurfaceModalVisible();
            if (modal || _map.ActiveSystemId != pointing.System || _map.FocusedShipId != pointing.Ship
                || _deployableInspector.IsPlacing != pointing.Deploy)
            {
                EndMapPointing(restoreFocus: !modal && GetViewport().GuiGetFocusOwner() == pointing.Opener);
            }
        }

        _navigationHint.Text = _mapPointing is not null && _map.PointingPosition is { Position: var point }
            ? UiLocalization.Text("ui.map.pointing_hint", ("x", point.X.Units), ("y", point.Y.Units))
            : _map.NavigationHint;
    }

    /// <summary>Interprets controller axes in the local map camera using frame time independent of simulation pacing.</summary>
    private void AdvanceMapPointing(float delta)
    {
        if (_mapPointing is null) return;
        float time = Math.Min(delta, 0.1f);
        if (_pointingPan != Vector2.Zero) _map.PanPointingReticle(_pointingPan.LimitLength() * (PointingPanSpeed * time));
        if (_pointingZoom != 0f) _map.ZoomPointingReticle(MathF.Exp(-_pointingZoom * PointingZoomSpeed * time));
    }

    /// <summary>Owns pointing inputs until the point is chosen or normal interface navigation resumes.</summary>
    private bool HandleMapPointingInput(InputEvent input)
    {
        if (_mapPointing is not { } pointing) return false;
        if (input is InputEventMouseButton { Pressed: true }
            or InputEventJoypadButton { ButtonIndex: JoyButton.Start, Pressed: true })
        {
            EndMapPointing();
            return false;
        }

        if (input is InputEventJoypadMotion motion)
        {
            float value = PointingAxis(motion.AxisValue);
            switch (motion.Axis)
            {
                case JoyAxis.LeftX: _pointingPan.X = value; break;
                case JoyAxis.LeftY: _pointingPan.Y = value; break;
                case JoyAxis.RightY: _pointingZoom = value; break;
            }
        }
        else if (input.IsActionPressed("ui_cancel"))
        {
            EndMapPointing();
        }
        else if (input.IsActionPressed("ui_accept"))
        {
            SystemPosition? position = _map.PointingPosition;
            EndMapPointing();
            if (position is { } chosen)
            {
                if (pointing.Deploy) SetDeploymentMapPosition(chosen);
                else OnDestinationRequested(chosen, pointing.Placement);
            }
        }
        else if (input.IsActionPressed("ui_left", allowEcho: true)) _map.NudgePointingReticle(Vector2.Left);
        else if (input.IsActionPressed("ui_right", allowEcho: true)) _map.NudgePointingReticle(Vector2.Right);
        else if (input.IsActionPressed("ui_up", allowEcho: true)) _map.NudgePointingReticle(Vector2.Up);
        else if (input.IsActionPressed("ui_down", allowEcho: true)) _map.NudgePointingReticle(Vector2.Down);
        else if (input is not (InputEventJoypadButton or InputEventKey)) return false;

        // Prevent the point or cancel press from also activating a focused native control.
        GetViewport().SetInputAsHandled();
        return true;
    }

    private static float PointingAxis(float value) =>
        MathF.CopySign(MathF.Max(0f, MathF.Abs(value) - PointingDeadZone) / (1f - PointingDeadZone), value);
}
