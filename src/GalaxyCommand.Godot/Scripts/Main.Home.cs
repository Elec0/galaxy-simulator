using GalaxyCommand.Content;
using GalaxyCommand.Simulation;
using Godot;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CryptographicRandomNumberGenerator = System.Security.Cryptography.RandomNumberGenerator;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
	private const string BuiltInContentDirectoryName = "BuiltInContent";
	private const string DevelopmentContentDirectoryName = "DevelopmentContent";
	private const string SaveDirectoryResourcePath = "user://saves";
	private static readonly PackageId PreviewPackageId = PackageId.Create("galaxy-command.preview");
	private static readonly LocalContentId PreviewScenarioId = LocalContentId.Create("visual-preview");
	private static readonly JsonSerializerOptions DiagnosticJson = new()
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	};

	private Control _home = null!;
	private Label _homeTitle = null!;
	private Control _homeMenu = null!;
	private Control _homeChoices = null!;
	private Control _homeFailure = null!;
	private ItemList _homeEntries = null!;
	private Label _homeEmpty = null!;
	private Button _homeOpen = null!;
	private Button _homeNewGame = null!;
	private Button _homeLoadGame = null!;
	private Button _homeContinue = null!;
	private Label _homeContinueTimestamp = null!;
	private Label _homeSessionStopped = null!;
	private LocalSaveSlot? _continueSlot;
	private Button _homeReturnFocus = null!;
	private Label _homeFailureText = null!;
	private Button _homeRetry = null!;
	private Button _homeTryBackup = null!;
	private Button _homeFailureBack = null!;
	private Action<int>? _openHomeEntry;
	private Action? _retryHomeOperation;
	private Action? _tryBackup;
	private Action? _leaveHomeFailure;

	private static string BuiltInContentDirectory => Path.Combine(AppContext.BaseDirectory, BuiltInContentDirectoryName);
	private static string PreviewPackageDirectory => Path.Combine(AppContext.BaseDirectory, DevelopmentContentDirectoryName, PreviewPackageId.Value);

	private void ConfigureHome()
	{
		_home = GetNodeOrNull<Control>("Home") ?? throw new InvalidDataException("The Home scene is missing.");
		_homeTitle = _home.GetNode<Label>("Center/Content/Title");
		_homeMenu = _home.GetNode<Control>("Center/Content/Menu");
		_homeChoices = _home.GetNode<Control>("Center/Content/Choices");
		_homeFailure = _home.GetNode<Control>("Center/Content/Failure");
		_homeEntries = _homeChoices.GetNode<ItemList>("Entries");
		_homeEmpty = _homeChoices.GetNode<Label>("Empty");
		_homeOpen = _homeChoices.GetNode<Button>("Open");
		_homeNewGame = _homeMenu.GetNode<Button>("NewGame");
		_homeLoadGame = _homeMenu.GetNode<Button>("LoadGame");
		_homeContinue = _homeMenu.GetNode<Button>("Continue");
		_homeContinueTimestamp = _homeMenu.GetNode<Label>("ContinueTimestamp");
		_homeSessionStopped = _homeMenu.GetNode<Label>("SessionStopped");
		_homeSessionStopped.Text = UiLocalization.Text("ui.home.session_stopped");
		_homeSessionStopped.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
		_homeSessionStopped.Visible = GetTree().HasMeta(SessionStoppedMetadata);
		if (_homeSessionStopped.Visible) GetTree().RemoveMeta(SessionStoppedMetadata);
		_homeContinue.Text = UiLocalization.Text("ui.home.continue");
		_homeContinue.Pressed += ContinueFromLastSave;
		_homeFailureText = _homeFailure.GetNode<Label>("Message");
		_homeRetry = _homeFailure.GetNode<Button>("Retry");
		_homeTryBackup = _homeFailure.GetNode<Button>("TryBackup");
		_homeFailureBack = _homeFailure.GetNode<Button>("Back");
		_homeNewGame.Text = UiLocalization.Text("ui.home.new_game");
		_homeNewGame.Pressed += () =>
		{
			_homeReturnFocus = _homeNewGame;
			ShowNewGameChoices();
		};
		_homeLoadGame.Text = UiLocalization.Text("ui.home.load_game");
		_homeLoadGame.Pressed += () =>
		{
			_homeReturnFocus = _homeLoadGame;
			ShowLoadGameChoices();
		};
		_homeReturnFocus = _homeNewGame;
		Button back = _homeChoices.GetNode<Button>("Back");
		back.Text = UiLocalization.Text("ui.home.back");
		back.Pressed += ShowHome;
		_homeOpen.Pressed += () =>
		{
			if (_homeEntries.GetSelectedItems() is [int index]) OpenHomeEntry(index);
		};
		_homeEntries.ItemSelected += _ => _homeOpen.Disabled = false;
		_homeEntries.ItemActivated += index => OpenHomeEntry((int)index);
		_homeTryBackup.Text = UiLocalization.Text("ui.home.try_backup");
		_homeTryBackup.Pressed += () => _tryBackup?.Invoke();
		_homeRetry.Pressed += () => _retryHomeOperation?.Invoke();
		_homeFailureBack.Pressed += () => _leaveHomeFailure?.Invoke();
		_homeFailureText.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
		ConfigureAutosaveSettings(_homeMenu.GetNode<Button>("AutosaveSettings"));
		ShowHome();
	}

	private void ShowHome()
	{
		SetHomePanel(_homeMenu, "ui.home.title");
		_continueSlot = CreateSaveLoader().FindLastCommittedSave();
		_homeContinue.Visible = _continueSlot is not null;
		_homeContinueTimestamp.Visible = DateTimeOffset.TryParse(_continueSlot?.CapturedAtUtc,
			CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset capturedAt);
		if (_homeContinueTimestamp.Visible)
		{
			string timestamp = capturedAt.ToLocalTime().ToString("g", UiLocalization.Culture);
			_homeContinueTimestamp.Text = UiLocalization.Text("ui.home.continue_timestamp", ("time", timestamp));
			_homeContinue.AccessibilityDescription = _homeContinueTimestamp.Text;
		}
		else _homeContinue.AccessibilityDescription = "";

		(_homeReturnFocus.Visible ? _homeReturnFocus : _homeNewGame).GrabFocus();
	}

	/// <summary>Loads the remembered primary through the same recovery choices as Load Game.</summary>
	private void ContinueFromLastSave()
	{
		if (_continueSlot is not { } slot) return;
		_homeReturnFocus = _homeContinue;
		LoadGame(slot);
	}

	private void SetHomePanel(Control panel, string title)
	{
		_homeTitle.Text = UiLocalization.Text(title);
		_homeMenu.Visible = panel == _homeMenu;
		_homeChoices.Visible = panel == _homeChoices;
		_homeFailure.Visible = panel == _homeFailure;
	}

	private void ShowHomeChoices(string title, string open, string empty, IReadOnlyList<string> entries, Action<int> choose)
	{
		SetHomePanel(_homeChoices, title);
		_homeEntries.AccessibilityName = UiLocalization.Text(title);
		_homeEntries.Clear();
		foreach (string entry in entries)
		{
			_homeEntries.AddItem(entry);
		}

		_openHomeEntry = choose;
		_homeOpen.Text = UiLocalization.Text(open);
		_homeOpen.Disabled = true;
		_homeEmpty.Text = UiLocalization.Text(empty);
		_homeEmpty.Visible = entries.Count == 0;
		_homeEntries.Visible = entries.Count > 0;
		_homeOpen.Visible = entries.Count > 0;
		if (entries.Count > 0) _homeEntries.GrabFocus();
		else _homeChoices.GetNode<Button>("Back").GrabFocus();
	}

	private void OpenHomeEntry(int index)
	{
		if (_homeChoices.IsVisibleInTree() && index >= 0 && index < _homeEntries.ItemCount)
			_openHomeEntry?.Invoke(index);
	}

	private void ShowHomeFailure(string title, string message, string back, Action leave, string retryLabel,
		Action? retry = null, Action? tryBackup = null)
	{
		SetHomePanel(_homeFailure, title);
		_homeFailureText.Text = message;
		_leaveHomeFailure = leave;
		_retryHomeOperation = retry;
		_tryBackup = tryBackup;
		_homeFailureBack.Text = UiLocalization.Text(back);
		_homeRetry.Text = UiLocalization.Text(retryLabel);
		_homeRetry.Visible = retry is not null;
		_homeTryBackup.Visible = tryBackup is not null;
		_homeFailureBack.GrabFocus();
	}

	private sealed record HomeScenario(PackageId Package, LocalContentId Id, Func<RandomRootSeed, StaticNewGameLoadResult> Load);

	private static StaticNewGameLoadResult LoadBuiltInScenario(RandomRootSeed seed) =>
		BuiltInNewGame.Load(BuiltInContentDirectory, seed, 1024, System.Environment.ProcessorCount);

	private static StaticNewGameLoadResult LoadPreviewScenario(RandomRootSeed seed) =>
		StaticNewGameLoader.Load([PreviewPackageDirectory], PreviewPackageId, PreviewScenarioId, seed, 1024,
			System.Environment.ProcessorCount);

	private void ShowNewGameChoices()
	{
		var options = new List<HomeScenario>
		{
			new(BuiltInNewGame.ScenarioPackageId, BuiltInNewGame.ScenarioId, LoadBuiltInScenario),
		};
		if (Directory.Exists(PreviewPackageDirectory))
			options.Add(new(PreviewPackageId, PreviewScenarioId, LoadPreviewScenario));

		var seed = RandomRootSeed.FromBytes(new byte[RandomRootSeed.ByteCount]);
		var admitted = new List<HomeScenario>();
		var names = new List<string>();
		foreach (HomeScenario option in options)
		{
			StaticNewGameLoadResult validation = option.Load(seed);
			if (!validation.IsSuccess) continue;
			StaticScenarioSource scenario = validation.Content!.Scenarios.Single(
				source => source.PackageId == option.Package && source.Id == option.Id);
			admitted.Add(option);
			names.Add(UiLocalization.ScenarioName(scenario));
		}

		ShowHomeChoices("ui.home.new_game", "ui.home.start", "ui.home.no_scenarios", names,
			index => StartNewGame(admitted[index]));
	}

	private void StartNewGame(HomeScenario option)
	{
		StaticNewGameLoadResult loaded = option.Load(RandomRootSeed.FromBytes(
			CryptographicRandomNumberGenerator.GetBytes(RandomRootSeed.ByteCount)));
		if (!loaded.IsSuccess)
		{
			GD.PrintErr("New game rejected: " + string.Join(", ", loaded.Diagnostics.Select(diagnostic => diagnostic.Kind)));
			ShowNewGameFailure(option);
			return;
		}

		GameSessionSetup setup = loaded.Setup!;
		GameSession? session = null;
		try
		{
			InitializePacing();
			session = new GameSession(setup, new HierarchicalNavigationPlanner(
				setup.ConnectorTopology, new ChebyshevLocalTravelTimeEstimator(millisecondsPerMapUnit: 10)));
			session.AdvanceTo(SimulationTime.Zero);
		}
		catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException
			or InvalidDataException or UnauthorizedAccessException)
		{
			session?.Dispose();
			GD.PrintErr($"New game failed: {error.GetType().Name}");
			ShowNewGameFailure(option);
			return;
		}

		ActivateSession(session, setup.Relationships.PlayerPrincipalId, setup.PlayerCommandSource, loaded.GalaxyLayout,
			ContentNames(loaded.Content!), session.CaptureCargoPriorityTypes());
	}

	private void ShowNewGameFailure(HomeScenario option) =>
		ShowHomeFailure("ui.home.new_game_failed", UiLocalization.Text("ui.home.new_game_failed_message"),
			"ui.home.back_to_scenarios", ShowNewGameChoices, "ui.home.retry", () => StartNewGame(option));

	private static LocalSaveGameLoader CreateSaveLoader()
	{
		var packages = new Dictionary<PackageId, string>
		{
			[BuiltInNewGame.ScenarioPackageId] = Path.Combine(BuiltInContentDirectory, BuiltInNewGame.ScenarioPackageId.Value),
		};
		if (Directory.Exists(PreviewPackageDirectory))
			packages.Add(PreviewPackageId, PreviewPackageDirectory);

		return new LocalSaveGameLoader(ProjectSettings.GlobalizePath(SaveDirectoryResourcePath), packages);
	}

	private void ShowLoadGameChoices()
	{
		LocalSaveDiscovery discovery = CreateSaveLoader().Discover();
		if (discovery.Failure is { } failure)
		{
			ReportSaveFailure("discovery", "", false, failure);
			ShowHomeFailure("ui.home.load_game", UiLocalization.Text("ui.home.save_list_unavailable"),
				"ui.home.back", ShowHome, "ui.home.retry", ShowLoadGameChoices);
			return;
		}

		ShowHomeChoices("ui.home.load_game", "ui.home.load", "ui.home.no_saves", SaveSlotNames(discovery.Slots),
			index => LoadGame(discovery.Slots[index]));
		for (int index = 0; index < discovery.Slots.Count; index++)
		{
			LocalSaveSlot slot = discovery.Slots[index];
			if (slot.CapturedAtUtc is { } timestamp)
				_homeEntries.SetItemTooltip(index, UiLocalization.Text("ui.home.save_details", ("slot", slot.SlotId), ("time", timestamp)));
		}
	}

	private static string[] SaveSlotNames(IReadOnlyList<LocalSaveSlot> slots)
	{
		var duplicateNames = slots.GroupBy(slot => slot.DisplayName ?? slot.SlotId, StringComparer.Ordinal)
			.Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
		return slots.Select(slot =>
		{
			string name = slot.DisplayName ?? slot.SlotId;
			return duplicateNames.Contains(name)
				? UiLocalization.Text("ui.home.save_duplicate_name", ("save", name), ("slot", slot.SlotId))
				: name;
		}).ToArray();
	}

	private void LoadGame(LocalSaveSlot slot, bool useBackup = false)
	{
		LocalSaveLoadResult result = CreateSaveLoader().Load(slot.SlotId, useBackup);
		if (result.Game is not { } game)
		{
			ShowLoadGameFailure(slot, useBackup, result.Failure!, result.BackupAvailable);
			return;
		}

		try
		{
			InitializePacing();
		}
		catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
		{
			game.Session.Dispose();
			ShowLoadGameFailure(slot, useBackup, new(LocalSaveFailureKind.Unexpected, error.GetType().Name, "$"), false);
			return;
		}

		ActivateSession(game.Session, game.PlayerPrincipalId, game.PlayerCommandSource, game.GalaxyLayout,
			ContentNames(game.Content), game.Session.CaptureCargoPriorityTypes());
	}

	/// <summary>Offers a fresh validation attempt and exposes backup only for a failed primary.</summary>
	private void ShowLoadGameFailure(LocalSaveSlot slot, bool useBackup, LocalSaveFailure failure, bool backupAvailable)
	{
		ReportSaveFailure("load", slot.SlotId, useBackup, failure);
		bool canRetry = failure.Kind is LocalSaveFailureKind.StorageAccess or LocalSaveFailureKind.IncompatibleContent
			or LocalSaveFailureKind.Unexpected;
		string message = UiLocalization.Text("ui.home.failed_save", ("save", slot.DisplayName ?? slot.SlotId),
			("reason", DescribeLoadFailure(failure)));
		ShowHomeFailure(useBackup ? "ui.home.load_backup_failed" : "ui.home.load_failed", message,
			"ui.home.back_to_saves", ShowLoadGameChoices, "ui.home.retry_load",
			canRetry ? () => LoadGame(slot, useBackup) : null,
			!useBackup && backupAvailable ? () => LoadGame(slot, useBackup: true) : null);
	}

	/// <summary>Formats a safe localized message without surfacing raw loader diagnostics.</summary>
	private static string DescribeLoadFailure(LocalSaveFailure failure)
	{
		if (failure.Kind == LocalSaveFailureKind.IncompatibleContent && failure.Content is { } content)
			return DescribeLoadContentFailure(content);

		return UiLocalization.Text(failure.Kind switch
		{
			LocalSaveFailureKind.Unavailable => "ui.home.save_unavailable",
			LocalSaveFailureKind.StorageAccess => "ui.home.save_access",
			LocalSaveFailureKind.Unreadable => "ui.home.save_unreadable",
			LocalSaveFailureKind.UnsupportedVersion => "ui.home.save_version",
			LocalSaveFailureKind.UpgradeFailed => "ui.home.save_upgrade",
			LocalSaveFailureKind.InvalidCheckpoint => "ui.home.save_checkpoint",
			LocalSaveFailureKind.IncompatibleRuntimePolicy => "ui.home.save_rules",
			LocalSaveFailureKind.IncompatibleContent => "ui.home.save_content",
			_ => "ui.home.save_unexpected",
		});
	}

	/// <summary>Chooses a remedy from the typed cause and the application's trusted package registrations.</summary>
	private static string DescribeLoadContentFailure(SaveContentFailure failure)
	{
		if (failure.PackageId is not { } package)
			return UiLocalization.Text(failure.Kind switch
			{
				SaveContentFailureKind.Missing => "ui.home.save_content_missing_unnamed",
				SaveContentFailureKind.Incompatible => "ui.home.save_content_incompatible_unnamed",
				SaveContentFailureKind.Invalid => "ui.home.save_content_invalid_unnamed",
				_ => "ui.home.save_content",
			});

		string key = failure.Kind switch
		{
			SaveContentFailureKind.Missing => "ui.home.save_content_missing",
			SaveContentFailureKind.Incompatible => "ui.home.save_content_incompatible",
			SaveContentFailureKind.Invalid when package == BuiltInNewGame.ScenarioPackageId => "ui.home.save_content_invalid_builtin",
			SaveContentFailureKind.Invalid when package == PreviewPackageId => "ui.home.save_content_invalid_addon",
			SaveContentFailureKind.Invalid => "ui.home.save_content_invalid",
			_ => "ui.home.save_content_named",
		};
		return UiLocalization.Text(key, ("package", package.Value));
	}

	/// <summary>Logs safe package and validation identifiers locally, with unverified details omitted.</summary>
	private static void ReportSaveFailure(string operation, string slot, bool backup, LocalSaveFailure failure)
	{
		string details = "";
		if (failure.Content is { } content)
		{
			details = " content=" + JsonSerializer.Serialize(new
			{
				cause = content.Kind.ToString(),
				package = content.PackageId?.Value,
				origin = content.PackageId == BuiltInNewGame.ScenarioPackageId ? "built-in"
					: content.PackageId == PreviewPackageId ? "development" : null,
				savedVersion = content.RequiredVersion?.Value,
				installedVersion = content.AvailableVersion?.Value,
				definition = content.DefinitionKey?.ToString(),
				code = content.Code,
				document = content.Document,
				field = content.FieldPath,
			}, DiagnosticJson);
		}
		GD.PrintErr($"Save {operation} {DateTimeOffset.UtcNow:O} build={typeof(Main).Assembly.GetName().Version} " +
			$"slot={slot} file={(backup ? "backup" : "primary")} kind={failure.Kind} code={failure.Code} field={failure.Path}{details}");
	}

	private static Dictionary<QualifiedContentKey, string> ContentNames(ResolvedContentSet content) =>
		content.Catalog.Definitions.ToDictionary(pair => pair.Key, pair => pair.Value.InvariantFallback);
}
