using Godot;

namespace GalaxyCommand.GodotClient;

/// <summary>Starts the desktop shell and keeps recovery available independently of the Home scene.</summary>
public partial class Startup : Control
{
	private const string StartupScenePath = "res://Scenes/Startup.tscn";
	private const string MainScenePath = "res://Scenes/Main.tscn";
	private const string FailedHomeSetup = "galaxy_command_failed_home_setup";

	private Control _failure = null!;
	private Button _retry = null!;

	/// <summary>Prepares recovery before attempting to open Home.</summary>
	public override void _Ready()
	{
		AutoTranslateMode = AutoTranslateModeEnum.Disabled;
		GetTree().AutoAcceptQuit = false;
		Main.InstallControllerFallbacks();

		_failure = GetNode<Control>("Center/Failure");
		_retry = _failure.GetNode<Button>("RetryStartup");
		_retry.Pressed += OpenHome;
		_failure.GetNode<Button>("QuitStartup").Pressed += () => GetTree().Quit();

		if (GetTree().HasMeta(FailedHomeSetup))
		{
			GetTree().RemoveMeta(FailedHomeSetup);
			ShowFailure();
		}
		else Callable.From(OpenHome).CallDeferred();
	}

	/// <summary>Attempts a fresh scene read so a repaired resource can succeed on Retry.</summary>
	private void OpenHome()
	{
		PackedScene? scene = ResourceLoader.Exists(MainScenePath, "PackedScene")
			? ResourceLoader.Load(MainScenePath, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PackedScene
			: null;
		Node? shell = scene?.Instantiate();
		if (shell is Main && GetTree().ChangeSceneToNode(shell) == Error.Ok) return;

		shell?.Free();
		GD.PrintErr("Startup could not open the desktop shell.");
		ShowFailure();
	}

	private void ShowFailure()
	{
		var preferences = Main.CreatePreferenceStore().Load();
		UiLocalization.ApplyLocale(preferences.Locale);
		_failure.GetNode<Label>("Title").Text = UiLocalization.Text("ui.home.startup_failed");
		_failure.GetNode<Label>("Message").Text = UiLocalization.Text("ui.home.startup_failed_message");
		_retry.Text = UiLocalization.Text("ui.home.retry_startup");
		_failure.GetNode<Button>("QuitStartup").Text = UiLocalization.Text("ui.home.quit");
		_failure.Show();
		AccessibilityVisuals.Apply(GetWindow(), this, preferences.Accessibility);
		_retry.GrabFocus();
	}

	/// <summary>Replaces an incomplete Home with recovery after Godot finishes entering the scene.</summary>
	internal static void RecoverFromHomeSetup(SceneTree tree)
	{
		tree.SetMeta(FailedHomeSetup, true);
		Callable.From(() => tree.ChangeSceneToFile(StartupScenePath)).CallDeferred();
	}

	/// <summary>Allows the native window close while no session has been started.</summary>
	public override void _Notification(int what)
	{
		if (what == NotificationWMCloseRequest) GetTree().Quit();
	}
}
