using GalaxyCommand.Client;
using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
	private enum SaveFlow { None, Manual, Leave, Quit }
	private sealed record DeferredSave(SaveFlow Flow, Action RestoreFocus, IReadOnlyList<BufferedApplicationInput> Inputs);

	private static readonly string SaveProducer = $"Galaxy Command {typeof(Main).Assembly.GetName().Version}";
	private SaveFlow _saveFlow;
	private DeferredSave? _deferredSave;
	private Button _saveGameButton = null!;
	private Button _leaveGameButton = null!;
	private Window _leaveWindow = null!;
	private Window _saveWindow = null!;
	private Window _overwriteWindow = null!;
	private Window _conflictWindow = null!;
	private Button _cancelLeave = null!;
	private Button _cancelOverwrite = null!;
	private Button _reloadSlots = null!;
	private Button _overwriteConflict = null!;
	private LineEdit _saveName = null!;
	private ItemList _saveSlots = null!;
	private Button _saveOverwrite = null!;
	private Label _saveStatus = null!;
	private Label _overwriteMessage = null!;
	private Label _conflictMessage = null!;
	private IReadOnlyList<LocalSaveSlot> _manualSlots = [];
	private LocalSaveSlot? _overwriteTarget;
	private string _suggestedSaveName = "";
	private Action? _restoreSaveFocus;

	private void ConfigureSessionSaveControls()
	{
		_saveGameButton = GetNode<Button>("Interface/Header/Content/ViewControls/SaveGame");
		_saveGameButton.Text = UiLocalization.Text("ui.save.game");
		_saveGameButton.Pressed += () => BeginSaveFlow(SaveFlow.Manual, _saveGameButton);
		_leaveGameButton = GetNode<Button>("Interface/Header/Content/ViewControls/LeaveGame");
		_leaveGameButton.Text = UiLocalization.Text("ui.save.leave");
		_leaveGameButton.Pressed += () => BeginSaveFlow(SaveFlow.Leave, _leaveGameButton);

		(_leaveWindow, VBoxContainer leave) = CreateSaveWindow("ExitSession", "ui.save.leave", CancelSaveFlow);
		AddSaveLabel(leave, "Message", UiLocalization.Text("ui.save.leave_message"));
		AddSaveButton(leave, "SaveAndLeave", "ui.save.save_and_leave", () =>
		{
			HideSurface(_leaveWindow);
			OpenSaveWindow();
		});
		AddSaveButton(leave, "Discard", "ui.save.discard", FinishLeavingSession);
		_cancelLeave = AddSaveButton(leave, "Cancel", "ui.save.cancel", CancelSaveFlow);

		(_saveWindow, VBoxContainer save) = CreateSaveWindow("SaveGame", "ui.save.game", CancelSaveFlow);
		string nameLabel = UiLocalization.Text("ui.save.name");
		AddSaveLabel(save, "NameLabel", nameLabel);
		_saveName = new LineEdit
		{
			Name = "Name",
			AccessibilityName = nameLabel,
			PlaceholderText = UiLocalization.Text("ui.save.name_default"),
		};
		save.AddChild(_saveName);
		_saveSlots = new ItemList
		{
			Name = "Slots",
			AccessibilityName = UiLocalization.Text("ui.save.slots"),
			CustomMinimumSize = new Vector2(0, 112),
		};
		_saveSlots.ItemSelected += OnSaveSlotSelected;
		save.AddChild(_saveSlots);
		_saveStatus = AddSaveLabel(save, "Status", "");
		_saveStatus.AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite;
		AddSaveButton(save, "SaveNew", "ui.save.new", () => WriteManualSave());
		_saveOverwrite = AddSaveButton(save, "Overwrite", "ui.save.overwrite", ConfirmSaveOverwrite);
		AddSaveButton(save, "Cancel", "ui.save.cancel", CancelSaveFlow);

		(_overwriteWindow, VBoxContainer overwrite) = CreateSaveWindow(
			"ConfirmOverwrite", "ui.save.overwrite", ReturnToSaveWindow);
		_overwriteMessage = AddSaveLabel(overwrite, "Message", "");
		AddSaveButton(overwrite, "Overwrite", "ui.save.overwrite", WriteConfirmedOverwrite);
		_cancelOverwrite = AddSaveButton(overwrite, "Cancel", "ui.save.cancel", ReturnToSaveWindow);

		(_conflictWindow, VBoxContainer conflict) = CreateSaveWindow(
			"SaveConflict", "ui.save.conflict", ReturnToSaveWindow);
		_conflictMessage = AddSaveLabel(conflict, "Message", "");
		_reloadSlots = AddSaveButton(conflict, "Reload", "ui.save.reload_slots", ReloadSaveSlots);
		AddSaveButton(conflict, "SaveNew", "ui.save.new", () => WriteManualSave());
		_overwriteConflict = AddSaveButton(conflict, "Overwrite", "ui.save.overwrite", WriteConfirmedOverwrite);
		AddSaveButton(conflict, "Cancel", "ui.save.cancel", ReturnToSaveWindow);
	}

	private (Window Window, VBoxContainer Content) CreateSaveWindow(string name, string title, Action cancel,
		bool scrollable = false)
	{
		var window = new Window
		{
			Name = name,
			Title = UiLocalization.Text(title),
			Visible = false,
			Transient = true,
			Exclusive = true,
			WrapControls = !scrollable,
		};
		window.CloseRequested += cancel;
		window.WindowInput += input =>
		{
			if (!input.IsActionPressed("ui_cancel")) return;
			window.SetInputAsHandled();
			cancel();
		};
		AddChild(window);
		var content = new VBoxContainer { Name = "Content" };
		content.AddThemeConstantOverride("separation", 8);
		Control frame = content;
		if (scrollable)
		{
			var scroll = new ScrollContainer
			{
				FollowFocus = true,
				HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			};
			content.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
			scroll.AddChild(content);
			frame = scroll;
		}
		window.AddChild(frame);
		frame.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		frame.OffsetLeft = 16;
		frame.OffsetTop = 16;
		frame.OffsetRight = -16;
		frame.OffsetBottom = -16;
		return (window, content);
	}

	private static Label AddSaveLabel(VBoxContainer content, string name, string text)
	{
		var label = new Label { Name = name, Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
		content.AddChild(label);
		return label;
	}

	/// <summary>Lets Godot transfer focus to the parent without redirecting it to the disappearing exclusive child.</summary>
	private static void HideSurface(Window window)
	{
		if (!window.Visible) return;
		window.GuiGetFocusOwner()?.ReleaseFocus();
		bool wasExclusive = window.Exclusive;
		window.Exclusive = false;
		window.Hide();
		window.Exclusive = wasExclusive;
	}

	private static Button AddSaveButton(VBoxContainer content, string name, string key, Action action)
	{
		var button = new Button { Name = name, Text = UiLocalization.Text(key) };
		button.Pressed += action;
		content.AddChild(button);
		return button;
	}

	/// <summary>Uses the same paused confirmation as Leave Game when a session is active.</summary>
	private void RequestApplicationClose()
	{
		if (_session is null)
		{
			GetTree().Quit();
			return;
		}

		if (_saveFlow == SaveFlow.Leave)
		{
			_saveFlow = SaveFlow.Quit;
			_leaveWindow.Title = UiLocalization.Text("ui.save.quit");
			return;
		}

		if (_saveFlow == SaveFlow.Manual) CancelSaveFlow();
		if (_deferredSave is { } pending)
		{
			_deferredSave = pending with { Flow = SaveFlow.Quit };
			return;
		}
		BeginSaveFlow(SaveFlow.Quit);
	}

	/// <summary>Settles the current timestamp and suspends further session input while the modal owns focus.</summary>
	private void BeginSaveFlow(SaveFlow flow, Control? opener = null, Action? returnToOpener = null)
	{
		if (_saveFlow != SaveFlow.None || _deferredSave is not null || !IsProcessing()) return;
		EndMapPointing();
		Action restoreFocus = returnToOpener ?? CaptureSurfaceFocus(opener ?? GetViewport().GuiGetFocusOwner());

		if (!CompleteSessionBoundary(pauseForLeave: flow != SaveFlow.Manual))
		{
			// Include the earlier captured actions, leaving later arrivals queued for after the modal.
			if (_boundaryInputs is not null) _deferredSave = new DeferredSave(flow, restoreFocus, _input.Drain());
			return;
		}
		OpenCompletedSaveFlow(flow, restoreFocus);
	}

	/// <summary>Starts the save request's earlier captured input after the current wave has completed.</summary>
	private IReadOnlyList<BufferedApplicationInput>? TakeDeferredSaveInputs()
	{
		if (_boundaryInputs is not null || _deferredSave is not { } pending) return null;
		_deferredSave = pending with { Inputs = [] };
		return pending.Inputs;
	}

	/// <summary>Hands focus to the deferred save only once its entire earlier input prefix has settled.</summary>
	private bool TryOpenDeferredSave()
	{
		if (_deferredSave is not { } pending) return false;
		if (pending.Inputs.Count > 0) return true;
		if (_sessionMenuSuspendsTicks)
		{
			SetProcess(false);
			return true;
		}

		_deferredSave = null;
		OpenCompletedSaveFlow(pending.Flow, pending.RestoreFocus);
		return true;
	}

	/// <summary>Opens the modal after command admission and same-timestamp work are complete.</summary>
	private void OpenCompletedSaveFlow(SaveFlow flow, Action restoreFocus)
	{
		_manualFlightClearRequested = true;
		SetProcess(false);
		_saveFlow = flow;
		_restoreSaveFocus = restoreFocus;

		if (flow == SaveFlow.Manual) OpenSaveWindow();
		else
		{
			_leaveWindow.Title = UiLocalization.Text(flow == SaveFlow.Quit ? "ui.save.quit" : "ui.save.leave");
			_leaveWindow.PopupCentered(new Vector2I(440, 180));
			_cancelLeave.GrabFocus();
		}
	}

	private void OpenSaveWindow()
	{
		_suggestedSaveName = "";
		_saveName.Clear();
		ReloadSaveSlots();
	}

	/// <summary>Refreshes slot metadata and clears the stale selection while retaining the current session and name.</summary>
	private void ReloadSaveSlots()
	{
		HideSurface(_conflictWindow);
		_overwriteTarget = null;
		LocalSaveDiscovery discovery = CreateSaveLoader().Discover(includeAutosaves: false);
		_manualSlots = discovery.Slots;
		_saveSlots.Clear();
		foreach (string name in SaveSlotNames(_manualSlots)) _saveSlots.AddItem(name);

		_saveOverwrite.Disabled = true;
		_saveStatus.Text = discovery.Failure is not null ? UiLocalization.Text("ui.home.save_list_unavailable")
			: _manualSlots.Count == 0 ? UiLocalization.Text("ui.home.no_saves") : "";
		_saveWindow.PopupCentered(new Vector2I(480, 340));
		_saveName.GrabFocus();
	}

	/// <summary>Suggests the selected slot's name when the field still contains its previous suggestion.</summary>
	private void OnSaveSlotSelected(long index)
	{
		LocalSaveSlot slot = _manualSlots[(int)index];
		string selectedName = slot.DisplayName ?? "";
		if (_saveName.Text == _suggestedSaveName) _saveName.Text = selectedName;
		_suggestedSaveName = selectedName;
		_saveOverwrite.Disabled = false;
	}

	/// <summary>Confirms the selected revision by name with Cancel as the initial focus.</summary>
	private void ConfirmSaveOverwrite()
	{
		if (_saveSlots.GetSelectedItems() is not [int index]) return;
		_overwriteTarget = _manualSlots[index];
		_overwriteMessage.Text = UiLocalization.Text("ui.save.confirm_overwrite",
			("save", _saveSlots.GetItemText(index)));
		HideSurface(_saveWindow);
		_overwriteWindow.PopupCentered(new Vector2I(440, 156));
		_cancelOverwrite.GrabFocus();
	}

	private void WriteConfirmedOverwrite()
	{
		if (_overwriteTarget is { } target) WriteManualSave(target);
	}

	/// <summary>Leaves only after a successful commit. Failed writes return to an editable modal on the same session.</summary>
	private void WriteManualSave(LocalSaveSlot? target = null)
	{
		if (_saveFlow == SaveFlow.None) return;
		if (!_session.IsHealthy)
		{
			RetireUnhealthySession();
			return;
		}

		LocalSaveGameLoader loader = CreateSaveLoader();
		DateTimeOffset capturedAt = DateTimeOffset.UtcNow;
		LocalManualSaveResult result = target is null
			? loader.SaveNew(_session, _saveName.Text, capturedAt, SaveProducer)
			: loader.Overwrite(_session, target, _saveName.Text, capturedAt, SaveProducer);
		if (result.IsSuccess)
		{
			if (result.MetadataFailure is { } metadataFailure)
				ReportSaveFailure("last-save metadata", result.Slot!.SlotId, false, metadataFailure);
			if (_saveFlow == SaveFlow.Manual)
			{
				_commandStatus = ("ui.save.saved", [("save", result.Slot!.DisplayName!)]);
				CancelSaveFlow();
			}
			else FinishLeavingSession();
			return;
		}

		LocalSaveFailure failure = result.Failure!;
		if (failure.Kind == LocalSaveFailureKind.StaleRevision)
		{
			_overwriteTarget = result.CurrentSlot;
			_overwriteConflict.Visible = _overwriteTarget?.RevisionToken is not null;
			string name = _overwriteTarget?.DisplayName ?? target!.DisplayName ?? target.SlotId;
			_conflictMessage.Text = UiLocalization.Text("ui.save.conflict_message", ("save", name));
			HideSurface(_saveWindow);
			HideSurface(_overwriteWindow);
			if (!_conflictWindow.Visible) _conflictWindow.PopupCentered(new Vector2I(464, 212));
			_reloadSlots.GrabFocus();
			return;
		}

		ReportSaveFailure("write", target?.SlotId ?? "", false, failure);
		ReturnToSaveWindow();
		_saveStatus.Text = UiLocalization.Text(failure.Path == "$.displayName"
			? "ui.save.invalid_name" : "ui.save.write_failed");
	}

	private void ReturnToSaveWindow()
	{
		HideSurface(_conflictWindow);
		HideSurface(_overwriteWindow);
		if (!_saveWindow.Visible) _saveWindow.PopupCentered(new Vector2I(480, 340));
		_saveName.GrabFocus();
	}

	private void CloseSaveWindows()
	{
		HideSurface(_leaveWindow);
		HideSurface(_saveWindow);
		HideSurface(_overwriteWindow);
		HideSurface(_conflictWindow);
		_overwriteTarget = null;
	}

	/// <summary>Restores active controls and preserves any pause applied when requesting leave.</summary>
	private void CancelSaveFlow()
	{
		if (_saveFlow == SaveFlow.None) return;
		CloseSaveWindows();
		_saveFlow = SaveFlow.None;
		RefreshPresentation();
		SetProcess(true);
		_restoreSaveFocus?.Invoke();
		_restoreSaveFocus = null;
	}

	/// <summary>Returns to a fresh Home scene, or exits after an explicit close request.</summary>
	private void FinishLeavingSession()
	{
		CloseSaveWindows();
		if (_saveFlow == SaveFlow.Quit)
		{
			GetTree().Quit();
			return;
		}

		// Finish native input propagation before detaching its viewport.
		Callable.From(ReloadHomeAfterLeave).CallDeferred();
	}

	/// <summary>A fresh Home carries no session, selection, camera, or activity state.</summary>
	private void ReloadHomeAfterLeave()
	{
		if (GetTree().ReloadCurrentScene() == Error.Ok) return;

		_commandStatus = ("ui.save.leave_failed", []);
		CancelSaveFlow();
	}
}
