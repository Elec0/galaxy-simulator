using GalaxyCommand.Client;
using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
	private const string SessionStoppedMetadata = "galaxy_command_session_stopped";
	private DeviceLocalPreferenceStore _autosavePreferenceStore = null!;
	private AutosavePreferences _autosavePreferences = AutosavePreferences.Defaults;
	private AutosaveSchedule _autosaveSchedule = null!;
	private Label _autosaveStatus = null!;
	private Button _autosaveSettingsButton = null!;
	private Window _autosaveSettingsWindow = null!;
	private CheckButton _autosaveEnabled = null!;
	private SpinBox _autosaveInterval = null!;
	private SpinBox _autosaveRetention = null!;
	private Label _autosaveSettingsStatus = null!;

	/// <summary>Opens the same device-local preference store for Home, startup recovery, and active sessions.</summary>
	internal static DeviceLocalPreferenceStore CreatePreferenceStore() =>
		new(ProjectSettings.GlobalizePath(DeviceLocalPreferenceDirectoryResourcePath));

	private void ConfigureAutosaveSettings(Button button)
	{
		_autosavePreferenceStore = CreatePreferenceStore();
		_autosavePreferences = _autosavePreferenceStore.Load().Autosave;
		_autosaveSettingsButton = button;
		button.Text = UiLocalization.Text("ui.autosave.settings");
		button.Pressed += ShowAutosaveSettings;

		(_autosaveSettingsWindow, VBoxContainer content) = CreateSaveWindow(
			"AutosaveSettings", "ui.autosave.settings", CloseAutosaveSettings);
		_autosaveEnabled = new CheckButton { Name = "Enabled", Text = UiLocalization.Text("ui.autosave.enabled") };
		content.AddChild(_autosaveEnabled);
		_autosaveInterval = AddAutosaveSetting(content, "Interval", "ui.autosave.interval",
			AutosavePreferences.MinimumIntervalMinutes, AutosavePreferences.MaximumIntervalMinutes);
		_autosaveRetention = AddAutosaveSetting(content, "Retention", "ui.autosave.retention",
			AutosavePreferences.MinimumRetentionCount, AutosavePreferences.MaximumRetentionCount);
		_autosaveSettingsStatus = AddSaveLabel(content, "Status", "");
		_autosaveSettingsStatus.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
		AddSaveButton(content, "Apply", "ui.autosave.apply", ApplyAutosaveSettings);
		AddSaveButton(content, "Cancel", "ui.save.cancel", CloseAutosaveSettings);
	}

	private static SpinBox AddAutosaveSetting(VBoxContainer content, string name, string key, int minimum, int maximum)
	{
		string label = UiLocalization.Text(key);
		AddSaveLabel(content, name + "Label", label);
		var input = new SpinBox { Name = name, MinValue = minimum, MaxValue = maximum, Step = 1, Rounded = true };
		content.AddChild(input);
		input.GetLineEdit().AccessibilityName = label;
		return input;
	}

	/// <summary>Shows the current device-local settings and keeps the store unchanged until Apply.</summary>
	private void ShowAutosaveSettings()
	{
		_autosavePreferences = _autosavePreferenceStore.Load().Autosave;
		_autosaveEnabled.ButtonPressed = _autosavePreferences.Enabled;
		_autosaveInterval.Value = _autosavePreferences.IntervalMinutes;
		_autosaveRetention.Value = _autosavePreferences.RetentionCount;
		_autosaveSettingsStatus.Text = _autosavePreferenceStore.LastLoadFailure is null
			? "" : UiLocalization.Text("ui.autosave.settings_read_failed");
		_autosaveSettingsWindow.PopupCentered(new Vector2I(440, 260));
		_autosaveEnabled.GrabFocus();
	}

	/// <summary>Commits entered numeric values and persists the settings through the shared preference store.</summary>
	private void ApplyAutosaveSettings()
	{
		_autosaveInterval.Apply();
		_autosaveRetention.Apply();
		var preferences = new AutosavePreferences(_autosaveEnabled.ButtonPressed,
			(int)_autosaveInterval.Value, (int)_autosaveRetention.Value);
		try
		{
			_autosavePreferenceStore.SaveAutosave(preferences);
		}
		catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
		{
			_autosaveSettingsStatus.Text = UiLocalization.Text("ui.autosave.settings_write_failed");
			return;
		}

		_autosavePreferences = preferences;
		CloseAutosaveSettings();
	}

	private void CloseAutosaveSettings()
	{
		HideSurface(_autosaveSettingsWindow);
		_autosaveSettingsButton.GrabFocus();
	}

	private void InitializeAutosave()
	{
		_autosaveSchedule = new AutosaveSchedule(_autosavePreferences, _monotonicClock.Elapsed);
		_autosaveStatus = GetNode<Label>("Interface/StatusPanel/Scroll/Margin/Content/AutosaveStatus");
		_autosaveStatus.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
	}

	/// <summary>Captures only at a healthy running boundary and retains healthy play on storage failures.</summary>
	private void TryAutosaveAtCompletedBoundary()
	{
		if (!_autosaveSchedule.TryBeginAtCompletedBoundary(_monotonicClock.Elapsed, _pacing.IsPaused)) return;

		LocalSaveGameLoader loader = CreateSaveLoader();
		LocalAutosaveResult saved = loader.SaveAutosave(_session, _autosavePreferences.RetentionCount,
			DateTimeOffset.UtcNow, SaveProducer);
		if (saved.Failure is { } failure)
		{
			ReportSaveFailure("autosave", "", false, failure);
			string key = loader.FindLastCommittedSave() is { Failure: null }
				? "ui.autosave.failed_previous" : "ui.autosave.failed";
			_autosaveStatus.Text = UiLocalization.Text(key);
			_autosaveStatus.Show();
			return;
		}

		_autosaveStatus.Visible = saved.CleanupFailure is not null || saved.MetadataFailure is not null;
		if (saved.CleanupFailure is { } cleanupFailure)
			ReportSaveFailure("autosave housekeeping", saved.Slot!.SlotId, false, cleanupFailure);
		if (saved.MetadataFailure is { } metadataFailure)
			ReportSaveFailure("last-save metadata", saved.Slot!.SlotId, false, metadataFailure);
		if (_autosaveStatus.Visible)
			_autosaveStatus.Text = UiLocalization.Text("ui.autosave.housekeeping_failed");
	}

	/// <summary>Clears failed gameplay through scene replacement and carries only the local Home notice forward.</summary>
	private void RetireUnhealthySession()
	{
		DiscardInputBoundary();
		SetProcess(false);
		SceneTree tree = GetTree();
		tree.SetMeta(SessionStoppedMetadata, true);
		if (tree.ReloadCurrentScene() == Error.Ok) return;

		if (_saveFlow != SaveFlow.None) CloseSaveWindows();
		_session.Dispose();
		_session = null!;
		_map.Hide();
		GetNode<CanvasLayer>("Interface").Hide();
		_home.Show();
		ShowHomeFailure("ui.home.startup_failed", UiLocalization.Text("ui.home.startup_failed_message"),
			"ui.home.quit", () => tree.Quit(), "ui.home.retry", () => tree.ReloadCurrentScene());
	}
}
