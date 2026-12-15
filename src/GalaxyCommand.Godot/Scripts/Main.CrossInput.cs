using GalaxyCommand.Client;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
    private static readonly GameplayShortcutAction[] ShortcutActions = Enum.GetValues<GameplayShortcutAction>();
    private static readonly GameplayShortcut[] ReservedShortcuts =
    [
        KeyboardShortcut(Key.Escape), KeyboardShortcut(Key.Up), KeyboardShortcut(Key.Down), KeyboardShortcut(Key.Left),
        KeyboardShortcut(Key.Right), KeyboardShortcut(Key.Enter), KeyboardShortcut(Key.KpEnter), KeyboardShortcut(Key.Tab),
        KeyboardShortcut(Key.Space),
        ControllerShortcut(JoyButton.Start), ControllerShortcut(JoyButton.DpadUp), ControllerShortcut(JoyButton.DpadDown),
        ControllerShortcut(JoyButton.DpadLeft), ControllerShortcut(JoyButton.DpadRight), ControllerShortcut(JoyButton.A),
        ControllerShortcut(JoyButton.B),
    ];

    private SceneTree? _crossInputTree;
    private DeviceLocalPreferenceStore _shortcutStore = null!;
    private GameplayShortcuts _shortcuts = GameplayShortcuts.Empty;
    private bool _invalidShortcutPreferences;
    private Window _crossSessionMenu = null!;
    private Window _shortcutWindow = null!;
    private Window _controllerPrompt = null!;
    private OptionButton _shortcutAction = null!;
    private OptionButton _shortcutFamily = null!;
    private Label _shortcutStatus = null!;
    private Label _shortcutConflictMessage = null!;
    private VBoxContainer _shortcutConflict = null!;
    private Control[] _shortcutFormControls = [];
    private Button _captureShortcutButton = null!;
    private Button _cancelShortcutConflict = null!;
    private Button _resumeMenuButton = null!;
    private Button _reconnectController = null!;
    private Button _continueKeyboard = null!;
    private Control? _crossMenuOpener;
    private Control? _shortcutOpener;
    private Control? _controllerPromptOpener;
    private Action? _returnFromShortcuts;
    private GameplayShortcuts? _proposedShortcuts;
    private bool _capturingShortcut;
    private bool _controllerDisconnectPending;
    private long? _activeController;

    /// <summary>Installs permanent native navigation and opens local input settings through shared modal controls.</summary>
    private void ConfigureCrossSurfaceInput()
    {
        InstallControllerFallbacks();
        _shortcutStore = CreatePreferenceStore();
        (_shortcuts, _invalidShortcutPreferences) = GameplayShortcuts.Load(_shortcutStore, ReservedShortcuts, IsBindableShortcut);
        ConfigureSessionMenu();
        ConfigureShortcutWindow();
        ConfigureControllerPrompt();
        _crossInputTree = GetTree();
        _crossInputTree.ProcessFrame += ShowPendingControllerPrompt;
        Input.JoyConnectionChanged += OnJoyConnectionChanged;
    }

    /// <summary>Detaches process-wide listeners before Home replaces the application scene.</summary>
    private void DisconnectCrossSurfaceInput()
    {
        if (_crossInputTree is not { } tree) return;
        tree.ProcessFrame -= ShowPendingControllerPrompt;
        Input.JoyConnectionChanged -= OnJoyConnectionChanged;
        _crossInputTree = null;
    }

    private void ConfigureSessionMenu()
    {
        (_crossSessionMenu, VBoxContainer content) = CreateSaveWindow("SessionMenu", "ui.input.menu", CloseSessionMenu, scrollable: true);
        _resumeMenuButton = AddSaveButton(content, "Resume", "ui.input.resume", CloseSessionMenu);
        Button accessibility = null!;
        accessibility = AddSaveButton(content, "Accessibility", "ui.input.accessibility", () =>
        {
            HideSurface(_crossSessionMenu);
            OpenAccessibilitySettings(accessibility, () => ReopenSessionMenu(accessibility));
        });
        Button controls = null!;
        controls = AddSaveButton(content, "Controls", "ui.input.controls", () =>
        {
            HideSurface(_crossSessionMenu);
            ShowInputRemapping(controls, () => ReopenSessionMenu(controls));
        });
        Button leave = null!;
        leave = AddSaveButton(content, "Leave", "ui.input.leave", () =>
        {
            HideSurface(_crossSessionMenu);
            _sessionMenuSuspendsTicks = false;
            SetProcess(true);
            BeginSaveFlow(SaveFlow.Leave, leave, () => ReopenSessionMenu(leave));
        });
        foreach (Control control in content.GetChildren().OfType<Control>())
            BindLocalCancel(_crossSessionMenu, control, CloseSessionMenu);
    }

    /// <summary>Opens the local menu immediately while an outstanding command wave finishes behind it.</summary>
    private void ShowSessionMenu(Control? opener = null)
    {
        if (_session is null || !IsProcessing() || CrossSurfaceModalVisible()) return;
        _crossMenuOpener = opener ?? GetViewport().GuiGetFocusOwner();
        if (_deferredSave is null && !CompleteSessionBoundary() && _boundaryInputs is null) return;
        RequestManualFlightKeyClear();
        ReopenSessionMenu(_resumeMenuButton);
    }

    /// <summary>Suspends ordinary ticks while a menu owns focus and continues any captured command wave.</summary>
    private void ReopenSessionMenu(Control focus)
    {
        _sessionMenuSuspendsTicks = true;
        SetProcess(_boundaryInputs is not null || _deferredSave is { Inputs.Count: > 0 });
        _crossSessionMenu.PopupCenteredClamped(new Vector2I(440, 235));
        focus.GrabFocus();
    }

    private void CloseSessionMenu()
    {
        HideSurface(_crossSessionMenu);
        _sessionMenuSuspendsTicks = false;
        SetProcess(true);
        RestoreSurfaceFocus(_crossMenuOpener);
    }

    private void ConfigureShortcutWindow()
    {
        (_shortcutWindow, VBoxContainer content) = CreateSaveWindow("InputBindings", "ui.input.controls", CancelShortcutWindow, scrollable: true);
        _shortcutAction = new OptionButton { Name = "Action", AccessibilityName = UiLocalization.Text("ui.input.action") };
        foreach (GameplayShortcutAction action in ShortcutActions)
            _shortcutAction.AddItem(UiLocalization.Text(ShortcutActionKey(action)), (int)action);
        _shortcutAction.ItemSelected += _ => RefreshShortcutStatus();
        content.AddChild(_shortcutAction);

        _shortcutFamily = new OptionButton { Name = "Family", AccessibilityName = UiLocalization.Text("ui.input.family") };
        _shortcutFamily.AddItem(UiLocalization.Text("ui.input.keyboard"), (int)GameplayShortcutFamily.Keyboard);
        _shortcutFamily.AddItem(UiLocalization.Text("ui.input.controller"), (int)GameplayShortcutFamily.Controller);
        _shortcutFamily.ItemSelected += _ => RefreshShortcutStatus();
        content.AddChild(_shortcutFamily);

        _shortcutStatus = AddSaveLabel(content, "Status", "");
        _shortcutStatus.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
        _captureShortcutButton = AddSaveButton(content, "Capture", "ui.input.capture", StartShortcutCapture);
        _captureShortcutButton.GuiInput += CaptureShortcutInput;
        _captureShortcutButton.FocusExited += () =>
        {
            if (_capturingShortcut) RefreshShortcutStatus();
        };
        AddSaveButton(content, "ResetAction", "ui.input.reset_action", () => ApplyShortcuts(_shortcuts.ResetAction(SelectedShortcutAction)));
        AddSaveButton(content, "ResetFamily", "ui.input.reset_family", () => ApplyShortcuts(_shortcuts.ResetFamily(SelectedShortcutFamily)));
        AddSaveButton(content, "ResetAll", "ui.input.reset_all", () => ApplyShortcuts(GameplayShortcuts.Empty));
        AddSaveButton(content, "Close", "ui.input.close", CloseShortcutWindow);
        _shortcutFormControls = content.GetChildren().OfType<Control>().ToArray();
        foreach (Control control in _shortcutFormControls)
            if (control != _captureShortcutButton) BindLocalCancel(_shortcutWindow, control, CancelShortcutWindow);

        _shortcutConflict = new VBoxContainer { Name = "Conflict", Visible = false };
        content.AddChild(_shortcutConflict);
        _shortcutConflictMessage = AddSaveLabel(_shortcutConflict, "Message", "");
        _shortcutConflictMessage.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
        Button keep = AddSaveButton(_shortcutConflict, "Confirm", "ui.input.confirm", ConfirmShortcutConflict);
        _cancelShortcutConflict = AddSaveButton(_shortcutConflict, "Cancel", "ui.input.cancel", CancelShortcutConflict);
        BindLocalCancel(_shortcutWindow, keep, CancelShortcutConflict);
        BindLocalCancel(_shortcutWindow, _cancelShortcutConflict, CancelShortcutConflict);
    }

    /// <summary>Shows a local shortcut editor with optional return to an enclosing surface.</summary>
    private void ShowInputRemapping(Control? opener = null, Action? returnToOpener = null)
    {
        _shortcutOpener = opener ?? GetViewport().GuiGetFocusOwner();
        _returnFromShortcuts = returnToOpener;
        RefreshShortcutStatus();
        _shortcutWindow.PopupCenteredClamped(new Vector2I(500, 400));
        _shortcutAction.GrabFocus();
    }

    private GameplayShortcutAction SelectedShortcutAction => (GameplayShortcutAction)_shortcutAction.GetSelectedId();
    private GameplayShortcutFamily SelectedShortcutFamily => (GameplayShortcutFamily)_shortcutFamily.GetSelectedId();

    private void RefreshShortcutStatus()
    {
        _capturingShortcut = false;
        if (_invalidShortcutPreferences)
        {
            _shortcutStatus.Text = UiLocalization.Text("ui.input.invalid_store");
            return;
        }

        _shortcutStatus.Text = _shortcuts.Get(SelectedShortcutAction, SelectedShortcutFamily) is { } shortcut
            ? UiLocalization.Text("ui.input.bound", ("binding", ShortcutDisplayName(shortcut)))
            : UiLocalization.Text("ui.input.unbound");
    }

    private void StartShortcutCapture()
    {
        _captureShortcutButton.GrabFocus();
        _capturingShortcut = true;
        _shortcutStatus.Text = UiLocalization.Text(SelectedShortcutFamily == GameplayShortcutFamily.Keyboard
            ? "ui.input.press_keyboard" : "ui.input.press_controller");
    }

    /// <summary>Consumes staged input before standard navigation can use it, while native cancel remains available.</summary>
    private void CaptureShortcutInput(InputEvent input)
    {
        if (input.IsActionPressed("ui_cancel"))
        {
            _captureShortcutButton.AcceptEvent();
            CancelShortcutWindow();
            return;
        }
        if (!_capturingShortcut) return;
        if (!TryReadShortcut(input, out GameplayShortcut shortcut) || shortcut.Family != SelectedShortcutFamily) return;

        _captureShortcutButton.AcceptEvent();
        _capturingShortcut = false;
        GameplayShortcutProposal proposal = _shortcuts.Propose(SelectedShortcutAction, shortcut, ReservedShortcuts);
        if (proposal.Configuration is not { } configuration)
        {
            _shortcutStatus.Text = UiLocalization.Text("ui.input.reserved");
            return;
        }

        if (proposal.Conflicts.Count == 0)
        {
            ApplyShortcuts(configuration);
            return;
        }

        var affected = proposal.Conflicts.Append(SelectedShortcutAction).Order()
            .Select(action => UiLocalization.Text(ShortcutActionKey(action)));
        _shortcutConflictMessage.Text = UiLocalization.Text("ui.input.conflict", ("actions", string.Join(", ", affected)));
        _proposedShortcuts = configuration;
        foreach (Control control in _shortcutFormControls) control.Hide();
        _shortcutConflict.Show();
        _cancelShortcutConflict.GrabFocus();
    }

    private void ConfirmShortcutConflict()
    {
        if (_proposedShortcuts is not { } proposal) return;
        CancelShortcutConflict();
        ApplyShortcuts(proposal);
    }

    private void CancelShortcutConflict()
    {
        _proposedShortcuts = null;
        _shortcutConflict.Hide();
        foreach (Control control in _shortcutFormControls) control.Show();
        _captureShortcutButton.GrabFocus();
        RefreshShortcutStatus();
    }

    private void CancelShortcutWindow()
    {
        if (_capturingShortcut) RefreshShortcutStatus();
        else if (_proposedShortcuts is not null) CancelShortcutConflict();
        else CloseShortcutWindow();
    }

    private void CloseShortcutWindow()
    {
        _capturingShortcut = false;
        HideSurface(_shortcutWindow);
        if (_returnFromShortcuts is { } restore) restore();
        else RestoreSurfaceFocus(_shortcutOpener);
        _returnFromShortcuts = null;
    }

    /// <summary>Publishes a shortcut change only after the shared preferences have committed it.</summary>
    private void ApplyShortcuts(GameplayShortcuts configuration)
    {
        try
        {
            configuration.Save(_shortcutStore);
            _shortcuts = configuration;
            _invalidShortcutPreferences = false;
            RefreshShortcutStatus();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _shortcutStatus.Text = UiLocalization.Text("ui.input.save_failed");
        }
    }

    private void ConfigureControllerPrompt()
    {
        (_controllerPrompt, VBoxContainer content) = CreateSaveWindow(
            "ControllerDisconnected", "ui.input.disconnected", ContinueUsingKeyboard, scrollable: true);
        Label message = AddSaveLabel(content, "Message", UiLocalization.Text("ui.input.disconnected_message"));
        message.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
        _reconnectController = AddSaveButton(content, "Reconnect", "ui.input.reconnect", ContinueUsingController);
        _continueKeyboard = AddSaveButton(content, "Continue", "ui.input.continue_keyboard", ContinueUsingKeyboard);
        BindLocalCancel(_controllerPrompt, _reconnectController, ContinueUsingKeyboard);
        BindLocalCancel(_controllerPrompt, _continueKeyboard, ContinueUsingKeyboard);
    }

    /// <summary>Pauses the active session when its last-used controller is lost and leaves the pause in place after reconnection.</summary>
    private void OnJoyConnectionChanged(long device, bool connected)
    {
        _reconnectController.Disabled = Input.GetConnectedJoypads().Count == 0;
        if (connected || _activeController != device || _session is null) return;
        _activeController = null;
        EndMapPointing();
        bool healthy = _deferredSave is null && (IsProcessing() ? CompleteSessionBoundary(pauseForLeave: true) : _session.IsHealthy);
        if (!healthy && _boundaryInputs is null && _deferredSave is null) return;

        if (healthy) _pacing.Pause();
        _controllerDisconnectPending = true;
    }

    /// <summary>Shows the recovery choice once an existing exclusive modal has returned control.</summary>
    private void ShowPendingControllerPrompt()
    {
        if (!_controllerDisconnectPending || _boundaryInputs is not null || _deferredSave is not null
            || CrossSurfaceModalVisible() || IsProcessing() && _input.Count > 0) return;
        _controllerDisconnectPending = false;
        _controllerPromptOpener = GetViewport().GuiGetFocusOwner();
        SetProcess(false);
        _controllerPrompt.PopupCenteredClamped(new Vector2I(480, 200));
        _continueKeyboard.GrabFocus();
    }

    private void ContinueUsingController()
    {
        var devices = Input.GetConnectedJoypads();
        if (devices.Count == 0) return;
        _activeController = devices[0];
        CloseControllerPrompt();
    }

    private void ContinueUsingKeyboard()
    {
        _activeController = null;
        CloseControllerPrompt();
    }

    private void CloseControllerPrompt()
    {
        HideSurface(_controllerPrompt);
        SetProcess(true);
        RestoreSurfaceFocus(_controllerPromptOpener);
    }

    private bool CrossSurfaceModalVisible() => GetChildren().OfType<Window>().Any(window => window.Visible);

    /// <summary>Honors the same cancel binding when input is delivered directly to a focused modal control.</summary>
    private static void BindLocalCancel(Window window, Control control, Action cancel)
    {
        control.GuiInput += input =>
        {
            if (!window.Visible || !input.IsActionPressed("ui_cancel")) return;
            control.AcceptEvent();
            cancel();
        };
    }

    /// <summary>Routes reserved menu and configured shortcuts without intercepting native focus navigation in dialogs.</summary>
    public override void _Input(InputEvent @event)
    {
        if (_crossInputTree is null) return;
        if (@event is InputEventJoypadButton { Pressed: true }
            || @event is InputEventJoypadMotion { AxisValue: >= 0.5f or <= -0.5f })
            _activeController = @event.Device;
        else if (@event is InputEventKey { Pressed: true } or InputEventMouseButton { Pressed: true })
            _activeController = null;

        if (_session is null || CrossSurfaceModalVisible() || _controllerDisconnectPending) return;
        if (HandleMapPointingInput(@event)) return;
        if (CaptureManualFlightKey(@event)) return;
        // The placement draft consumes local cancel before Escape can open the session menu.
        if (_deployableInspector.IsPlacing && @event.IsActionPressed("ui_cancel"))
        {
            GetViewport().SetInputAsHandled();
            CancelDeployment();
            return;
        }
        if (!TryReadShortcut(@event, out GameplayShortcut shortcut)) return;
        if (shortcut == KeyboardShortcut(Key.Escape) || shortcut == ControllerShortcut(JoyButton.Start))
        {
            GetViewport().SetInputAsHandled();
            ShowSessionMenu();
            return;
        }

        if (_deployableInspector.IsPlacing && @event is InputEventKey
            && GetViewport().GuiGetFocusOwner() is LineEdit) return;

        GameplayShortcutAction[] actions = _shortcuts.ActionsFor(shortcut);
        if (actions.Length == 0) return;
        GetViewport().SetInputAsHandled();
        foreach (GameplayShortcutAction action in actions) ExecuteShortcut(action);
    }

    private void ExecuteShortcut(GameplayShortcutAction action)
    {
        switch (action)
        {
            case GameplayShortcutAction.TogglePause:
                _pauseOrResume.EmitSignal(Button.SignalName.Pressed);
                break;
            case GameplayShortcutAction.Slower:
                _input.EnqueuePacing(new ApplicationPacingAction.DecreaseSpeed());
                break;
            case GameplayShortcutAction.Faster:
                _input.EnqueuePacing(new ApplicationPacingAction.IncreaseSpeed());
                break;
            case GameplayShortcutAction.Galaxy:
                if (GetNode<Button>("Interface/Header/Content/ViewControls/Galaxy") is { Visible: true, Disabled: false })
                    _map.ShowGalaxy();
                break;
            case GameplayShortcutAction.Recenter:
                _map.Recenter();
                break;
            case GameplayShortcutAction.CancelOrders:
                if (!_cancelOrders.Disabled) CancelSelectedOrders();
                break;
            case GameplayShortcutAction.OpenMenu:
                ShowSessionMenu();
                break;
        }
    }

    /// <summary>Installs native menu bindings for both Home and the independent startup recovery surface.</summary>
    internal static void InstallControllerFallbacks()
    {
        AddNativeControllerFallback("ui_up", JoyButton.DpadUp);
        AddNativeControllerFallback("ui_down", JoyButton.DpadDown);
        AddNativeControllerFallback("ui_left", JoyButton.DpadLeft);
        AddNativeControllerFallback("ui_right", JoyButton.DpadRight);
        AddNativeControllerFallback("ui_accept", JoyButton.A);
        AddNativeControllerFallback("ui_cancel", JoyButton.B);
    }

    private static void AddNativeControllerFallback(string action, JoyButton button)
    {
        var input = new InputEventJoypadButton { ButtonIndex = button, Device = -1 };
        if (!InputMap.ActionHasEvent(action, input)) InputMap.ActionAddEvent(action, input);
    }

    private static bool TryReadShortcut(InputEvent input, out GameplayShortcut shortcut)
    {
        shortcut = input switch
        {
            InputEventKey { Pressed: true, Echo: false, ShiftPressed: false, CtrlPressed: false, AltPressed: false, MetaPressed: false } key
                => KeyboardShortcut(key.Keycode),
            InputEventJoypadButton { Pressed: true } controller => ControllerShortcut(controller.ButtonIndex),
            _ => default,
        };
        return IsBindableShortcut(shortcut);
    }

    private static bool IsBindableShortcut(GameplayShortcut shortcut) => shortcut.Family switch
    {
        GameplayShortcutFamily.Keyboard => (Key)shortcut.Code is not (Key.None or Key.Unknown or Key.Shift or Key.Ctrl or Key.Alt or Key.Meta)
            && Enum.IsDefined((Key)shortcut.Code),
        GameplayShortcutFamily.Controller => (JoyButton)shortcut.Code is not (JoyButton.Invalid or JoyButton.Max)
            && Enum.IsDefined((JoyButton)shortcut.Code),
        _ => false,
    };

    private static GameplayShortcut KeyboardShortcut(Key key) => new(GameplayShortcutFamily.Keyboard, (long)key);
    private static GameplayShortcut ControllerShortcut(JoyButton button) => new(GameplayShortcutFamily.Controller, (long)button);

    private static string ShortcutDisplayName(GameplayShortcut shortcut) => shortcut.Family == GameplayShortcutFamily.Keyboard
        ? OS.GetKeycodeString((Key)shortcut.Code) : ((JoyButton)shortcut.Code).ToString();

    private static string ShortcutActionKey(GameplayShortcutAction action) => action switch
    {
        GameplayShortcutAction.TogglePause => "ui.input.toggle_pause",
        GameplayShortcutAction.Slower => "ui.input.slower",
        GameplayShortcutAction.Faster => "ui.input.faster",
        GameplayShortcutAction.Galaxy => "ui.input.galaxy",
        GameplayShortcutAction.Recenter => "ui.input.recenter",
        GameplayShortcutAction.CancelOrders => "ui.input.cancel_orders",
        _ => "ui.input.menu",
    };
}
