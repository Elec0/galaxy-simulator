using GalaxyCommand.Client;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
	private Window? _pacingSettingsWindow;
	private CheckButton _pauseOnDialogueSetting = null!;
	private Label _manualFlightSpeedCapLabel = null!;
	private OptionButton _manualFlightSpeedCapPicker = null!;
	private Label _pacingSettingsStatus = null!;
	private Button _applyPacingSettings = null!;
	private Button _resetPacingSettings = null!;
	private Button _backFromPacingSettings = null!;
	private PacingSettingRow[] _pacingSettingsRows = [];
	private PacingPreferenceSnapshot _pacingSettingsOriginal = null!;

	/// <summary>Loads the device-local policy and offers only caps supported by the current speed ladder.</summary>
	private void ShowPacingSettings()
	{
		Window window = _pacingSettingsWindow ??= CreatePacingSettingsWindow();
		window.Title = UiLocalization.Text("ui.pacing.settings.title");
		_pauseOnDialogueSetting.Text = UiLocalization.Text("ui.pacing.settings.pause_required");
		_applyPacingSettings.Text = UiLocalization.Text("ui.pacing.settings.apply");
		_resetPacingSettings.Text = UiLocalization.Text("ui.pacing.settings.reset");
		_backFromPacingSettings.Text = UiLocalization.Text("ui.home.back");
		_pacingSettingsStatus.Text = "";

		DeviceLocalPreferenceStore store = CreatePreferenceStore();
		_pacingSettingsOriginal = store.Load().Pacing;
		bool canReset = store.LastLoadFailure is null;
		bool canApply = canReset && LoadPacingSettingChoices();
		if (!canReset)
			_pacingSettingsStatus.Text = UiLocalization.Text("ui.pacing.settings.read_failed");
		_pauseOnDialogueSetting.ButtonPressed = _pacingSettingsOriginal.PauseWhenResponseRequiredDialogueOpens;
		_pauseOnDialogueSetting.Disabled = !canApply;
		_manualFlightSpeedCapPicker.Disabled = !canApply;
		foreach (PacingSettingRow row in _pacingSettingsRows) row.Picker.Disabled = !canApply;
		_applyPacingSettings.Disabled = !canApply;
		_resetPacingSettings.Disabled = !canReset;
		window.PopupCenteredClamped(new Vector2I(570, 455));
		(canApply ? (Control)_pauseOnDialogueSetting : _backFromPacingSettings).GrabFocus();
	}

	/// <summary>Sets up native focus and keeps the settings in a scroll container for large text.</summary>
	private Window CreatePacingSettingsWindow()
	{
		(Window window, VBoxContainer content) = CreateSaveWindow(
			"PacingSettings", "ui.pacing.settings.title", ClosePacingSettings, scrollable: true);
		_pauseOnDialogueSetting = new CheckButton { Name = "PauseOnDialogue" };
		content.AddChild(_pauseOnDialogueSetting);
		_manualFlightSpeedCapLabel = AddSaveLabel(content, "ManualFlightSpeedCapLabel", "");
		_manualFlightSpeedCapPicker = new OptionButton
		{
			Name = "ManualFlightSpeedCap",
			FitToLongestItem = false,
			ClipText = true,
		};
		content.AddChild(_manualFlightSpeedCapPicker);
		_pacingSettingsRows =
		[
			AddPacingSettingRow(content, "InformationalDialogue", "ui.pacing.settings.information",
				ApplicationPacingEventCategories.InformationalDialogueForegrounded),
			AddPacingSettingRow(content, "OffscreenCombat", "ui.pacing.settings.combat",
				ApplicationPacingEventCategories.PlayerAssetOffscreenCombatStarted),
		];
		_pacingSettingsStatus = AddSaveLabel(content, "Status", "");
		_pacingSettingsStatus.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
		_applyPacingSettings = AddSaveButton(content, "Apply", "ui.pacing.settings.apply", ApplyPacingSettings);
		_resetPacingSettings = AddSaveButton(content, "Reset", "ui.pacing.settings.reset", ResetPacingSettings);
		_backFromPacingSettings = AddSaveButton(content, "Back", "ui.home.back", ClosePacingSettings);
		foreach (Control control in content.GetChildren().OfType<Control>())
			BindLocalCancel(window, control, ClosePacingSettings);
		ApplyAccessibilityVisuals(_accessibility);
		return window;
	}

	private static PacingSettingRow AddPacingSettingRow(VBoxContainer content, string name, string labelKey,
		ApplicationPacingEventCategoryId category)
	{
		Label label = AddSaveLabel(content, name + "Label", "");
		var picker = new OptionButton { Name = name, FitToLongestItem = false, ClipText = true };
		content.AddChild(picker);
		return new PacingSettingRow(labelKey, label, picker, category);
	}

	/// <summary>Preserves unavailable stored caps when the player applies changes to other fields.</summary>
	private bool LoadPacingSettingChoices()
	{
		ApplicationPacingController pacing;
		try
		{
			pacing = PacingSpeedLadderFile.Load(ProjectSettings.GlobalizePath(PacingSpeedLadderResourcePath));
		}
		catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
		{
			_pacingSettingsStatus.Text = UiLocalization.Text("ui.pacing.settings.speed_unavailable");
			return false;
		}

		LoadManualFlightCapChoices(pacing.RunningSpeedMultipliers);
		var defaults = ApplicationEventPacingPolicies.CreateInitialDefaults();
		foreach (PacingSettingRow row in _pacingSettingsRows)
		{
			row.Label.Text = UiLocalization.Text(row.LabelKey);
			row.Picker.AccessibilityName = row.Label.Text;
			row.Picker.Clear();
			row.Actions.Clear();
			AddPacingChoice(row, new ApplicationEventPacingAction.Ignore(), UiLocalization.Text("ui.pacing.settings.ignore"));
			AddPacingChoice(row, new ApplicationEventPacingAction.Pause(), UiLocalization.Text("ui.pacing.settings.pause"));
			foreach (double multiplier in pacing.RunningSpeedMultipliers)
				AddPacingChoice(row, new ApplicationEventPacingAction.Cap(multiplier),
					UiLocalization.Text("ui.pacing.settings.cap", ("speed", multiplier.ToString(UiLocalization.Culture))));

			ApplicationEventPacingAction saved = _pacingSettingsOriginal.EventPacingOverrides.GetValueOrDefault(
				row.Category, defaults[row.Category]);
			int selection = row.Actions.IndexOf(saved);
			if (selection < 0 && saved is ApplicationEventPacingAction.Cap unavailable)
			{
				selection = row.Actions.Count;
				AddPacingChoice(row, unavailable, UiLocalization.Text("ui.pacing.settings.cap_unavailable",
					("speed", unavailable.Multiplier.ToString(UiLocalization.Culture))));
				row.Picker.SetItemDisabled(selection, true);
				_pacingSettingsStatus.Text = UiLocalization.Text("ui.pacing.settings.cap_defaults");
			}
			row.Picker.Select(selection);
		}
		return true;
	}

	/// <summary>Retains a saved cap across ladder changes until the player explicitly selects a replacement.</summary>
	private void LoadManualFlightCapChoices(IReadOnlyList<double> multipliers)
	{
		_manualFlightSpeedCapLabel.Text = UiLocalization.Text("ui.pacing.settings.manual_flight_cap");
		_manualFlightSpeedCapPicker.AccessibilityName = _manualFlightSpeedCapLabel.Text;
		_manualFlightSpeedCapPicker.Clear();
		double saved = _pacingSettingsOriginal.ManualFlightSpeedCap;
		int selection = -1;
		foreach (double multiplier in multipliers)
		{
			int index = _manualFlightSpeedCapPicker.ItemCount;
			_manualFlightSpeedCapPicker.AddItem(UiLocalization.Text("ui.pacing.multiplier",
				("speed", multiplier.ToString(UiLocalization.Culture))));
			_manualFlightSpeedCapPicker.SetItemMetadata(index, multiplier);
			if (multiplier == saved)
				selection = index;
		}

		if (selection < 0)
		{
			selection = _manualFlightSpeedCapPicker.ItemCount;
			_manualFlightSpeedCapPicker.AddItem(UiLocalization.Text("ui.pacing.settings.cap_unavailable",
				("speed", saved.ToString(UiLocalization.Culture))));
			_manualFlightSpeedCapPicker.SetItemMetadata(selection, saved);
			_manualFlightSpeedCapPicker.SetItemDisabled(selection, true);
			_pacingSettingsStatus.Text = UiLocalization.Text("ui.pacing.settings.cap_defaults");
		}
		_manualFlightSpeedCapPicker.Select(selection);
	}

	private static void AddPacingChoice(PacingSettingRow row, ApplicationEventPacingAction action, string label)
	{
		row.Picker.AddItem(label);
		row.Actions.Add(action);
	}

	/// <summary>Publishes the draft through the shared store before returning to Home settings.</summary>
	private void ApplyPacingSettings()
	{
		var overrides = new Dictionary<ApplicationPacingEventCategoryId, ApplicationEventPacingAction>(
			_pacingSettingsOriginal.EventPacingOverrides);
		var defaults = ApplicationEventPacingPolicies.CreateInitialDefaults();
		foreach (PacingSettingRow row in _pacingSettingsRows)
		{
			ApplicationEventPacingAction action = row.Actions[row.Picker.Selected];
			if (overrides.ContainsKey(row.Category) || action != defaults[row.Category])
				overrides[row.Category] = action;
		}

		try
		{
			CreatePreferenceStore().SavePacing(new PacingPreferenceSnapshot(
				_pauseOnDialogueSetting.ButtonPressed, overrides,
				_manualFlightSpeedCapPicker.GetSelectedMetadata().AsDouble()));
		}
		catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
		{
			_pacingSettingsStatus.Text = UiLocalization.Text("ui.pacing.settings.write_failed");
			return;
		}
		ClosePacingSettings();
	}

	private void ResetPacingSettings() =>
		ConfirmPreferenceReset(_pacingSettingsWindow!, _pacingSettingsStatus, "ui.pacing.settings.reset_message",
			CreatePreferenceStore().ResetPacing, ShowPacingSettings);

	private void ClosePacingSettings()
	{
		HideSurface(_pacingSettingsWindow!);
		ShowGeneralSettings("Pacing");
	}

	private sealed record PacingSettingRow(string LabelKey, Label Label, OptionButton Picker,
		ApplicationPacingEventCategoryId Category)
	{
		internal List<ApplicationEventPacingAction> Actions { get; } = [];
	}
}
