using GalaxyCommand.Client;
using Godot;
using Timer = Godot.Timer;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
	private const string ReturnToSettingsMetadata = "galaxy_command_return_to_settings";
	private DeviceLocalPreferenceStore _settingsStore = null!;
	private Window _generalSettings = null!;
	private OptionButton _language = null!;
	private Label _settingsStatus = null!;
	private Button _resetAll = null!;
	private Button[] _categorySettings = [];
	private Window _confirmPreferenceReset = null!;
	private Label _resetDescription = null!;
	private Button _resetConfirm = null!;
	private Button _resetCancel = null!;
	private Timer _resetExpiry = null!;
	private Action<bool>? _finishPreferenceReset;

	private void InitializeLocalSettings()
	{
		_settingsStore = CreatePreferenceStore();
		UiLocalization.ApplyLocale(_settingsStore.Load().Locale);
	}

	/// <summary>Creates the Home settings and confirmation surfaces using the shared modal focus behavior.</summary>
	private void ConfigureGeneralSettings()
	{
		Button settings = _homeMenu.GetNode<Button>("Settings");
		settings.Text = UiLocalization.Text("ui.settings.title");
		settings.Pressed += ShowGeneralSettings;

		(_generalSettings, VBoxContainer content) = CreateSaveWindow(
			"GeneralSettings", "ui.settings.title", CloseGeneralSettings, scrollable: true);
		_language = AddAccessibilityField(content, "Language", "ui.settings.language");
		_language.AddItem(UiLocalization.Text("ui.settings.automatic"));
		foreach (string locale in UiLocalization.SupportedLocales)
			_language.AddItem(UiLocalization.Text("ui.settings.locale." + locale));
		_language.ItemSelected += index => ChooseLanguage((int)index);

		_settingsStatus = AddSaveLabel(content, "Status", "");
		_settingsStatus.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
		Button pacing = AddSaveButton(content, "Pacing", "ui.settings.pacing", () =>
		{
			HideSurface(_generalSettings);
			ShowPacingSettings();
		});
		Button resetLanguage = AddSaveButton(content, "ResetLanguage", "ui.settings.reset_language",
			() => ConfirmGeneralReset("ui.settings.reset_language", () => _settingsStore.SaveLocale(null)));
		Button resetAutosave = AddSaveButton(content, "ResetAutosave", "ui.settings.reset_autosave",
			() => ConfirmGeneralReset("ui.settings.reset_autosave", _settingsStore.ResetAutosave));
		Button resetAccessibility = AddSaveButton(content, "ResetAccessibility", "ui.settings.reset_accessibility",
			() => ConfirmGeneralReset("ui.settings.reset_accessibility", _settingsStore.ResetAccessibility, previewDefaults: true));
		_categorySettings = [pacing, resetLanguage, resetAutosave, resetAccessibility];
		_resetAll = AddSaveButton(content, "ResetAll", "ui.settings.reset_all",
			() => ConfirmGeneralReset("ui.settings.reset_all_message", _settingsStore.ResetAll, previewDefaults: true));
		AddSaveButton(content, "Close", "ui.input.close", CloseGeneralSettings);
		foreach (Control control in content.GetChildren().OfType<Control>())
			BindLocalCancel(_generalSettings, control, CloseGeneralSettings);

		void CancelReset() => _finishPreferenceReset?.Invoke(false);
		(_confirmPreferenceReset, VBoxContainer confirmation) = CreateSaveWindow(
			"ConfirmPreferenceReset", "ui.settings.reset_title", CancelReset);
		_resetDescription = AddSaveLabel(confirmation, "Description", "");
		_resetConfirm = AddSaveButton(confirmation, "Reset", "ui.settings.reset", () => _finishPreferenceReset?.Invoke(true));
		_resetCancel = AddSaveButton(confirmation, "Cancel", "ui.save.cancel", CancelReset);
		BindLocalCancel(_confirmPreferenceReset, _resetConfirm, CancelReset);
		BindLocalCancel(_confirmPreferenceReset, _resetCancel, CancelReset);
		_resetExpiry = new Timer { OneShot = true, IgnoreTimeScale = true, ProcessMode = ProcessModeEnum.Always };
		_resetExpiry.Timeout += CancelReset;
		AddChild(_resetExpiry);

		if (!GetTree().HasMeta(ReturnToSettingsMetadata)) return;
		GetTree().RemoveMeta(ReturnToSettingsMetadata);
		ShowGeneralSettings();
	}

	private void ShowGeneralSettings() => ShowGeneralSettings(null);

	/// <summary>Reopens settings and restores the originating category or focuses recovery when the store is invalid.</summary>
	private void ShowGeneralSettings(string? focusName)
	{
		RefreshGeneralSettings();
		_generalSettings.PopupCenteredClamped(new Vector2I(520, 510));
		if (_language.Disabled) _resetAll.GrabFocus();
		else if (focusName is not null && _generalSettings.FindChild(focusName, true, false) is Control control)
			control.GrabFocus();
		else _language.GrabFocus();
	}

	/// <summary>Synchronizes language selection and category availability with the underlying document.</summary>
	private void RefreshGeneralSettings()
	{
		DeviceLocalPreferenceSnapshot preferences = _settingsStore.Load();
		_language.Select(0);
		for (int index = 0; index < UiLocalization.SupportedLocales.Count; index++)
		{
			if (UiLocalization.SupportedLocales[index] == preferences.Locale) _language.Select(index + 1);
		}

		bool invalid = _settingsStore.LastLoadFailure is not null;
		_language.Disabled = invalid;
		foreach (Button button in _categorySettings) button.Disabled = invalid;
		_settingsStatus.Text = invalid ? UiLocalization.Text("ui.settings.read_failed") : "";
	}

	private void CloseGeneralSettings()
	{
		HideSurface(_generalSettings);
		_homeMenu.GetNode<Button>("Settings").GrabFocus();
	}

	/// <summary>Changes the presentation locale only after the preference has been saved.</summary>
	private void ChooseLanguage(int index)
	{
		try
		{
			_settingsStore.SaveLocale(index == 0 ? null : UiLocalization.SupportedLocales[index - 1]);
		}
		catch (Exception error) when (IsPreferenceWriteFailure(error))
		{
			RefreshGeneralSettings();
			_settingsStatus.Text = UiLocalization.Text("ui.settings.write_failed");
			return;
		}

		RefreshGeneralSettings();
		RefreshHomeLocale();
	}

	/// <summary>Rebuilds localized Home controls if a different installed language actually took effect.</summary>
	private void RefreshHomeLocale()
	{
		string oldLocale = TranslationServer.GetLocale();
		UiLocalization.ApplyLocale(_settingsStore.Load().Locale);
		if (TranslationServer.GetLocale() == oldLocale) return;

		// This settings surface is available only on Home. Rebuilding its controls
		// never unloads an active session or rewrites a save.
		SceneTree tree = GetTree();
		tree.SetMeta(ReturnToSettingsMetadata, true);
		if (tree.ReloadCurrentScene() == Error.Ok) return;

		tree.RemoveMeta(ReturnToSettingsMetadata);
		TranslationServer.SetLocale(oldLocale);
		_settingsStatus.Text = UiLocalization.Text("ui.settings.language_reopen");
	}

	private void ConfirmGeneralReset(string descriptionKey, Action reset, bool previewDefaults = false) =>
		ConfirmPreferenceReset(_generalSettings, _settingsStatus, descriptionKey, reset, ReloadResetPreferences,
			previewDefaults);

	/// <summary>Confirms a reset and preserves the source draft and focus when cancelled or rejected.</summary>
	private void ConfirmPreferenceReset(Window source, Label status, string descriptionKey, Action reset, Action reopen,
		bool previewDefaults = false)
	{
		Control? previousFocus = source.GuiGetFocusOwner();
		Vector2I previousSize = source.Size;
		AccessibilityPreferences defaults = AccessibilityPreferences.Defaults;
		bool visualPreview = previewDefaults && (_accessibility.Contrast != defaults.Contrast
			|| _accessibility.BrightnessPercent != defaults.BrightnessPercent
			|| _accessibility.UiScalePercent != defaults.UiScalePercent
			|| _accessibility.TextScalePercent != defaults.TextScalePercent);

		string description = UiLocalization.Text(descriptionKey);
		_resetDescription.Text = visualPreview
			? UiLocalization.Text("ui.settings.reset_preview", ("description", description), ("seconds", VisualConfirmationSeconds))
			: description;
		_resetConfirm.Text = UiLocalization.Text(visualPreview ? "ui.access.keep" : "ui.settings.reset");
		_resetCancel.Text = UiLocalization.Text(visualPreview ? "ui.access.revert" : "ui.save.cancel");
		_finishPreferenceReset = keep =>
		{
			_finishPreferenceReset = null;
			_resetExpiry.Stop();
			HideSurface(_confirmPreferenceReset);
			if (visualPreview) ApplyAccessibilityVisuals(_accessibility);
			if (keep)
			{
				try
				{
					reset();
				}
				catch (Exception error) when (IsPreferenceWriteFailure(error))
				{
					status.Text = UiLocalization.Text("ui.settings.write_failed");
					source.PopupCenteredClamped(previousSize);
					previousFocus?.GrabFocus();
					return;
				}
				reopen();
				return;
			}
			source.PopupCenteredClamped(previousSize);
			previousFocus?.GrabFocus();
		};
		HideSurface(source);
		if (visualPreview)
		{
			ApplyAccessibilityVisuals(defaults);
			_resetExpiry.Start(VisualConfirmationSeconds);
		}
		_confirmPreferenceReset.PopupCenteredClamped(new Vector2I(500, 190));
		_resetCancel.GrabFocus();
	}

	/// <summary>Refreshes each Home subsystem from the reset document without touching any slot or game state.</summary>
	private void ReloadResetPreferences()
	{
		_autosavePreferences = _autosavePreferenceStore.Load().Autosave;
		bool onboardingCompleted = _accessibility.OnboardingCompleted;
		_accessibility = _accessibilityStore.Load().Accessibility;
		// A reset can restore onboarding for the next launch without interrupting this visit to Settings.
		if (onboardingCompleted && !_accessibility.OnboardingCompleted)
		{
			_accessibility = _accessibility.WithOnboardingCompleted();
			GetTree().SetMeta(AccessibilityOnboardingMetadata, true);
		}
		ApplyAccessibilityVisuals(_accessibility);
		(_shortcuts, _invalidShortcutPreferences) = GameplayShortcuts.Load(_shortcutStore, ReservedShortcuts, IsBindableShortcut);
		ShowGeneralSettings();
		RefreshHomeLocale();
	}

	private static bool IsPreferenceWriteFailure(Exception error) =>
		error is IOException or UnauthorizedAccessException or InvalidOperationException;
}
