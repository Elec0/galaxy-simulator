using GalaxyCommand.Client;
using Godot;
using Timer = Godot.Timer;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
    private const string AccessibilityOnboardingMetadata = "galaxy_command_accessibility_onboarding";
    private const int VisualConfirmationSeconds = 15;
    private DeviceLocalPreferenceStore _accessibilityStore = null!;
    private AccessibilityPreferences _accessibility = AccessibilityPreferences.Defaults;
    private AccessibilityPreferences? _visualPreview;
    private Action? _returnFromAccessibility;
    private Action? _returnFromVisualPreview;
    private Window _accessibilityOnboarding = null!;
    private Window _accessibilitySettings = null!;
    private Window _confirmAccessibility = null!;
    private Timer _accessibilityExpiry = null!;
    private Button _homeAccessibility = null!;
    private Control _onboardingHeading = null!;
    private OptionButton _accessibilityPreset = null!;
    private OptionButton _accessibilityContrast = null!;
    private OptionButton _accessibilityColorVision = null!;
    private OptionButton _accessibilityUiScale = null!;
    private OptionButton _accessibilityTextScale = null!;
    private OptionButton _accessibilityBrightness = null!;
    private Button _revertAccessibility = null!;
    private Label _accessibilityStatus = null!;

    private void ConfigureAccessibility()
    {
        _accessibilityStore = CreatePreferenceStore();
        _accessibility = _accessibilityStore.Load().Accessibility;
        if (GetTree().HasMeta(AccessibilityOnboardingMetadata))
            _accessibility = _accessibility.WithOnboardingCompleted();

        _homeAccessibility = _homeMenu.GetNode<Button>("AccessibilitySettings");
        _homeAccessibility.Text = UiLocalization.Text("ui.access.settings");
        _homeAccessibility.Pressed += () => OpenAccessibilitySettings(_homeAccessibility);

        (_accessibilityOnboarding, VBoxContainer onboarding) = CreateSaveWindow(
            "AccessibilityOnboarding", "ui.access.onboarding_title", () => _onboardingHeading.GrabFocus());
        _onboardingHeading = AddSaveLabel(onboarding, "Heading", UiLocalization.Text("ui.access.onboarding_prompt"));
        _onboardingHeading.FocusMode = Control.FocusModeEnum.All;
        AddSaveButton(onboarding, "OpenSettings", "ui.access.open", () => AcknowledgeAccessibility(openSettings: true));
        AddSaveButton(onboarding, "ContinueDefaults", "ui.access.defaults", () => AcknowledgeAccessibility(openSettings: false));

        (_accessibilitySettings, VBoxContainer settings) = CreateSaveWindow(
            "AccessibilitySettings", "ui.access.settings", CloseAccessibilitySettings, scrollable: true);
        _accessibilityPreset = AddAccessibilityOption(settings, "Preset", "ui.access.preset",
            [(0, "ui.access.default"), (1, "ui.access.high_dark"), (2, "ui.access.high_light"),
             (3, "ui.access.large_text"), (4, "ui.access.custom")]);
        _accessibilityPreset.SetItemDisabled((int)AccessibilityPreset.Custom, true);
        _accessibilityPreset.ItemSelected += _ => PreviewAccessibility(AccessibilityPreferences.FromPreset(
            (AccessibilityPreset)_accessibilityPreset.GetSelectedId(), _accessibility.OnboardingCompleted, _accessibility.ColorVision));
        _accessibilityContrast = AddAccessibilityOption(settings, "Contrast", "ui.access.contrast",
            [(0, "ui.access.default"), (1, "ui.access.high_dark"), (2, "ui.access.high_light")]);
        _accessibilityColorVision = AddAccessibilityOption(settings, "ColorVision", "ui.access.color_vision",
            [(0, "ui.access.default"), (1, "ui.access.protanopia"), (2, "ui.access.deuteranopia"), (3, "ui.access.tritanopia")]);
        _accessibilityUiScale = AddAccessibilityPercent(settings, "UiScale", "ui.access.ui_scale", [100, 125, 150]);
        _accessibilityTextScale = AddAccessibilityPercent(settings, "TextScale", "ui.access.text_scale", [100, 125, 150, 175, 200]);
        _accessibilityBrightness = AddAccessibilityPercent(settings, "Brightness", "ui.access.brightness", [80, 90, 100, 110, 120]);
        foreach (OptionButton option in new[] { _accessibilityContrast, _accessibilityColorVision, _accessibilityUiScale,
                     _accessibilityTextScale, _accessibilityBrightness })
            option.ItemSelected += _ => PreviewAccessibility(EditedAccessibility, option);

        AddSaveLabel(settings, "PreviewHelp", UiLocalization.Text("ui.access.preview_help"));
        _accessibilityStatus = AddSaveLabel(settings, "Status", "");
        _accessibilityStatus.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
        AddSaveButton(settings, "Controls", "ui.input.controls", () =>
        {
            HideSurface(_accessibilitySettings);
            ShowInputRemapping(returnToOpener: () => ShowAccessibilityWindow(settings.GetNode<Button>("Controls")));
        });
        AddSaveButton(settings, "Close", "ui.input.close", CloseAccessibilitySettings);

        (_confirmAccessibility, VBoxContainer confirmation) = CreateSaveWindow(
            "ConfirmAccessibility", "ui.access.confirm", RevertAccessibility);
        AddSaveLabel(confirmation, "Countdown", UiLocalization.Text("ui.access.timeout", ("seconds", VisualConfirmationSeconds)));
        AddSaveButton(confirmation, "Keep", "ui.access.keep", KeepAccessibility);
        _revertAccessibility = AddSaveButton(confirmation, "Revert", "ui.access.revert", RevertAccessibility);
        _accessibilityExpiry = new Timer { OneShot = true, IgnoreTimeScale = true, ProcessMode = ProcessModeEnum.Always };
        _accessibilityExpiry.Timeout += RevertAccessibility;
        AddChild(_accessibilityExpiry);

        ApplyAccessibilityVisuals(_accessibility);
        if (!_accessibility.OnboardingCompleted)
        {
            _accessibilityOnboarding.PopupCenteredClamped(new Vector2I(470, 195));
            _onboardingHeading.GrabFocus();
        }
    }

    private AccessibilityPreferences EditedAccessibility => _accessibility.WithVisualChoices(
        (AccessibilityContrast)_accessibilityContrast.GetSelectedId(), (AccessibilityColorVision)_accessibilityColorVision.GetSelectedId(),
        _accessibilityTextScale.GetSelectedId(), _accessibilityUiScale.GetSelectedId(), _accessibilityBrightness.GetSelectedId());

    private static OptionButton AddAccessibilityOption(VBoxContainer content, string name, string label,
        (int Id, string Key)[] choices)
    {
        var option = AddAccessibilityField(content, name, label);
        foreach ((int id, string key) in choices) option.AddItem(UiLocalization.Text(key), id);
        return option;
    }

    private static OptionButton AddAccessibilityPercent(VBoxContainer content, string name, string label, int[] values)
    {
        var option = AddAccessibilityField(content, name, label);
        foreach (int value in values) option.AddItem(UiLocalization.Text("ui.access.percent", ("value", value)), value);
        return option;
    }

    private static OptionButton AddAccessibilityField(VBoxContainer content, string name, string label)
    {
        string text = UiLocalization.Text(label);
        AddSaveLabel(content, name + "Label", text);
        var option = new OptionButton { Name = name, AccessibilityName = text, FitToLongestItem = false };
        content.AddChild(option);
        return option;
    }

    /// <summary>Persists either explicit first-launch choice while leaving the current visuals intact.</summary>
    private void AcknowledgeAccessibility(bool openSettings)
    {
        AccessibilityPreferences acknowledged = _accessibility.WithOnboardingCompleted();
        if (_accessibilityStore.LastLoadFailure is not null || !TrySaveAccessibility(acknowledged))
            GetTree().SetMeta(AccessibilityOnboardingMetadata, true);
        _accessibility = acknowledged;
        HideSurface(_accessibilityOnboarding);
        if (openSettings) OpenAccessibilitySettings(_homeAccessibility);
        else RestoreSurfaceFocus(_homeContinue.Visible ? _homeContinue : _homeNewGame);
    }

    /// <summary>Opens the same device-local settings from Home and the active game menu.</summary>
    private void OpenAccessibilitySettings(Control? opener = null, Action? returnToOpener = null)
    {
        _returnFromAccessibility = returnToOpener ?? CaptureSurfaceFocus(opener ?? GetViewport().GuiGetFocusOwner());
        _accessibilityStatus.Text = _accessibilityStore.LastLoadFailure is null
            ? "" : UiLocalization.Text("ui.access.read_failed");
        ShowAccessibilityWindow(_accessibilityPreset);
    }

    private void ShowAccessibilityWindow(Control focus)
    {
        SetAccessibilityOptions(_accessibility);
        _accessibilitySettings.PopupCenteredClamped(new Vector2I(560, 655));
        focus.GrabFocus();
    }

    private void CloseAccessibilitySettings()
    {
        HideSurface(_accessibilitySettings);
        _returnFromAccessibility?.Invoke();
        _returnFromAccessibility = null;
    }

    /// <summary>Applies independent color-vision choices immediately and protects higher-impact visual changes with a timeout.</summary>
    private void PreviewAccessibility(AccessibilityPreferences updated, Control? source = null)
    {
        if (!_accessibilitySettings.Visible || updated == _accessibility) return;
        _accessibilityStatus.Text = "";
        ApplyAccessibilityVisuals(updated);
        if (updated.Contrast == _accessibility.Contrast && updated.UiScalePercent == _accessibility.UiScalePercent
            && updated.TextScalePercent == _accessibility.TextScalePercent && updated.BrightnessPercent == _accessibility.BrightnessPercent)
        {
            if (TrySaveAccessibility(updated)) _accessibility = updated;
            else
            {
                ApplyAccessibilityVisuals(_accessibility);
                _accessibilityStatus.Text = UiLocalization.Text("ui.access.write_failed");
            }
            SetAccessibilityOptions(_accessibility);
            return;
        }

        _visualPreview = updated;
        _returnFromVisualPreview = () => ShowAccessibilityWindow(source ?? _accessibilityPreset);
        HideSurface(_accessibilitySettings);
        _confirmAccessibility.PopupCenteredClamped(new Vector2I(480, 170));
        _revertAccessibility.GrabFocus();
        _accessibilityExpiry.Start(VisualConfirmationSeconds);
    }

    private void KeepAccessibility() => ResolveVisualPreview(keep: true);
    private void RevertAccessibility() => ResolveVisualPreview(keep: false);

    /// <summary>Accepts a preview only after persistence succeeds. Every other exit restores the last usable values.</summary>
    private void ResolveVisualPreview(bool keep)
    {
        if (_visualPreview is not { } updated) return;
        _accessibilityExpiry.Stop();
        _visualPreview = null;
        if (keep)
        {
            if (TrySaveAccessibility(updated)) _accessibility = updated;
            else _accessibilityStatus.Text = UiLocalization.Text("ui.access.write_failed");
        }
        ApplyAccessibilityVisuals(_accessibility);
        HideSurface(_confirmAccessibility);
        _returnFromVisualPreview?.Invoke();
        _returnFromVisualPreview = null;
    }

    private bool TrySaveAccessibility(AccessibilityPreferences settings)
    {
        try
        {
            _accessibilityStore.SaveAccessibility(settings);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            GD.PrintErr($"Accessibility preferences could not be saved: {error.GetType().Name}");
            return false;
        }
    }

    private void SetAccessibilityOptions(AccessibilityPreferences settings)
    {
        _accessibilityPreset.Select((int)settings.Preset);
        _accessibilityContrast.Select((int)settings.Contrast);
        _accessibilityColorVision.Select((int)settings.ColorVision);
        _accessibilityUiScale.Select(_accessibilityUiScale.GetItemIndex(settings.UiScalePercent));
        _accessibilityTextScale.Select(_accessibilityTextScale.GetItemIndex(settings.TextScalePercent));
        _accessibilityBrightness.Select(_accessibilityBrightness.GetItemIndex(settings.BrightnessPercent));
    }

    private void ApplyAccessibilityVisuals(AccessibilityPreferences preferences) =>
        AccessibilityVisuals.Apply(GetWindow(), this, preferences);

    /// <summary>Captures a return path before a transient surface moves or removes the opener.</summary>
    private Action CaptureSurfaceFocus(Control? opener)
    {
        Control[] siblings = opener?.GetParent()?.GetChildren().OfType<Control>().ToArray() ?? [];
        int index = Array.IndexOf(siblings, opener);
        Control?[] order = [opener, .. siblings.Skip(index + 1), .. siblings.Take(Math.Max(index, 0)).Reverse()];
        return () =>
        {
            foreach (Control? control in order)
            {
                if (!CanRestoreFocus(control)) continue;
                control!.GrabFocus();
                return;
            }
            SurfaceFallback().GrabFocus();
        };
    }

    private void RestoreSurfaceFocus(Control? opener) =>
        (CanRestoreFocus(opener) ? opener! : SurfaceFallback()).GrabFocus();

    private Control SurfaceFallback() => _session is null ? _homeNewGame : _mapRecords;

    private static bool CanRestoreFocus(Control? control) => control is not null && IsInstanceValid(control)
        && control.IsVisibleInTree() && control.FocusMode != Control.FocusModeEnum.None && control is not BaseButton { Disabled: true };
}
