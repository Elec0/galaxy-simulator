using GalaxyCommand.Content;
using GalaxyCommand.Client;
using GalaxyCommand.Simulation;
using Godot;
using System.Diagnostics;
using System.Globalization;

namespace GalaxyCommand.GodotClient;

public partial class Main : Node
{
	private const int MaximumFactCountPerRefresh = 64;
	private const int MaximumRecentFacts = 32;
	private const string PacingSpeedLadderResourcePath = "res://pacing-speeds.txt";
	private const string DeviceLocalPreferenceDirectoryResourcePath = "user://preferences";
	private bool _allowDebugDialoguePicker;

	private CommandSource _player = null!;
	private PrincipalId _playerPrincipalId;
	private GameSession _session = null!;
	private GalaxyMap _map = null!;
	private Label _status = null!;
	private Label _pacingState = null!;
	private Label _pacingConfiguration = null!;
	private Label _pacingExplanation = null!;
	private Label _view = null!;
	private Label _navigationHint = null!;
	private Label _inspector = null!;
	private Button _pauseOrResume = null!;
	private Container _pacingPresets = null!;
	private readonly List<GamePresentationFactEnvelope> _recentFacts = [];
	private ApplicationPacingController _pacing = null!;
	private ApplicationPacingPreferenceState _pacingPreferences = null!;
	private ApplicationEventPacingInbox _eventPacingInbox = null!;
	private readonly ApplicationInputBuffer _input = new();
	private readonly Stopwatch _monotonicClock = Stopwatch.StartNew();
	private GameFactSequence? _factCursor;
	private bool _factHistoryTruncated;
	private GamePresentationSnapshot _presentation = null!;
	private (string Key, (string Name, object Value)[] Arguments) _commandStatus = ("ui.session.select_ship", []);
	private ApplicationEventPacingBatchResult? _lastPacingEvent;

	/// <summary>Prepares Home and keeps simulation processing disabled until session admission succeeds.</summary>
	public override void _Ready()
	{
		// UiLocalization resolves complete templates explicitly; native automatic
		// translation must not translate literal arguments or pseudo-transform them again.
		AutoTranslateMode = AutoTranslateModeEnum.Disabled;
		SetProcess(false);
		GetTree().AutoAcceptQuit = false;
		try
		{
			InitializeLocalSettings();
			ConfigureHome();
			ConfigureCrossSurfaceInput();
			ConfigureAccessibility();
			ConfigureGeneralSettings();
		}
		catch (Exception error)
		{
			// Partial initialization may already have exposed Home or onboarding.
			_home?.Hide();
			foreach (Window window in GetChildren().OfType<Window>()) HideSurface(window);
			GD.PrintErr($"Startup could not prepare Home: {error.GetType().Name}");
			Startup.RecoverFromHomeSetup(GetTree());
		}
	}

	private void InitializePacing()
	{
		_pacing = PacingSpeedLadderFile.Load(
			ProjectSettings.GlobalizePath(PacingSpeedLadderResourcePath));
		_pacingPreferences = ApplicationPacingPreferences.Load(
			CreatePreferenceStore(),
			_pacing);
		_pacing.SetManualFlightSpeedCap(_pacingPreferences.ManualFlightSpeedCap);
		_eventPacingInbox = new ApplicationEventPacingInbox(
			new ApplicationEventPacingController(
				_pacing,
				_pacingPreferences.EventPacing.Policies));
	}

	private void ActivateSession(
		GameSession session,
		PrincipalId playerPrincipalId,
		CommandSource player,
		IReadOnlyList<StaticGalaxyLayoutEntry>? galaxyLayout,
		ResolvedContentSet content,
		IReadOnlyList<QualifiedContentKey> cargoTypes)
	{
		_session = session;
		_playerPrincipalId = playerPrincipalId;
		_player = player;
		_contentNames = ContentNames(content);
		_allowDebugDialoguePicker = OS.IsDebugBuild() && content.PackageOrder.Contains(PreviewPackageId);
		_knownCargoTypes = cargoTypes;
		_map = GetNode<GalaxyMap>("GalaxyMap");
		_map.ConfigureGalaxyLayout(galaxyLayout, _contentNames);
		GetNode<Button>("Interface/Header/Content/ViewControls/Galaxy").Visible = galaxyLayout is not null;
		_status = GetNode<Label>("Interface/StatusPanel/Scroll/Margin/Content/Status");
		ConfigureOrderPreparationStatus();
		GetNode<ScrollContainer>("Interface/StatusPanel/Scroll").AccessibilityName = UiLocalization.Text("ui.access.session_status");
		_pacingState = GetNode<Label>(
			"Interface/StatusPanel/Scroll/Margin/Content/PacingControls/State");
		_pacingConfiguration = GetNode<Label>(
			"Interface/StatusPanel/Scroll/Margin/Content/PacingConfiguration");
		_pacingExplanation = GetNode<Label>(
			"Interface/StatusPanel/Scroll/Margin/Content/PacingExplanation");
		_view = GetNode<Label>("Interface/Header/Content/View");
		_navigationHint = GetNode<Label>("Interface/Header/Content/NavigationHint");
		_inspector = GetNode<Label>("Interface/StatusPanel/Scroll/Margin/Content/Inspector");
		ConfigureActivity();
		_pauseOrResume = GetNode<Button>(
			"Interface/StatusPanel/Scroll/Margin/Content/PacingControls/PauseOrResume");
		_pacingPresets = GetNode<Container>(
			"Interface/StatusPanel/Scroll/Margin/Content/PacingControls/Presets");
		ConfigurePacingControls();
		ConfigureMapPointing();
		LocalizeSessionHeader();
		_map.SelectionChanged += OnSelectionChanged;
		_map.ViewChanged += OnMapViewChanged;
		_map.DestinationRequested += OnDestinationRequested;
		ConfigureCargoControls();
		ConfigureManualFlight();
		ConfigureDialogueControls();
		ConfigureSessionSaveControls();
		Button menu = GetNode<Button>("Interface/Header/Content/ViewControls/GameMenu");
		menu.Text = UiLocalization.Text("ui.input.menu");
		menu.Pressed += () => ShowSessionMenu(menu);
		InitializeAutosave();
		ApplyAccessibilityVisuals(_accessibility);
		RefreshPresentation();
		_home.Hide();
		_map.Show();
		GetNode<CanvasLayer>("Interface").Show();
		_mapRecords.GrabFocus();
		SetProcess(true);
	}

	/// <summary>Pumps captured input while route planning holds the simulation timestamp.</summary>
	public override void _Process(double delta)
	{
		if (!_sessionMenuSuspendsTicks) AdvanceMapPointing((float)delta);
		IReadOnlyList<BufferedApplicationInput>? saveInputs = TakeDeferredSaveInputs();
		bool hold = _sessionMenuSuspendsTicks || _deferredSave is not null || _controllerDisconnectPending;
		bool pause = _controllerDisconnectPending || _deferredSave is { Flow: SaveFlow.Leave or SaveFlow.Quit, Inputs.Count: 0 };
		if (!CompleteSessionBoundary(hold ? TimeSpan.Zero : TimeSpan.FromSeconds(delta), pause, saveInputs)) return;
		if (TryOpenDeferredSave()) return;
		if (_sessionMenuSuspendsTicks)
		{
			SetProcess(false);
			return;
		}
		if (!_controllerDisconnectPending) TryAutosaveAtCompletedBoundary();
	}

	/// <summary>Finishes the captured wave before advancing, publishing presentation, or allowing a save.</summary>
	private bool CompleteSessionBoundary(TimeSpan? elapsed = null, bool pauseForLeave = false,
		IReadOnlyList<BufferedApplicationInput>? providedInputs = null)
	{
		try
		{
			if (_session.IsHealthy)
			{
				bool heldAcrossFrames = _boundaryInputs is not null;
				if (!heldAcrossFrames)
				{
					// Manual pacing input in the new wave overrides automatic event responses.
					ApplyPendingEventPacing();
					SynchronizeManualFlightBoundary();
					_boundaryInputs = providedInputs ?? _input.Drain();
				}
				if (!DrainBufferedInput(elapsed.HasValue)) return false;
				FinishInputBoundary();
				if (pauseForLeave) _pacing.Pause();
				SynchronizeManualFlightBoundary();
				// Render time spent preparing commands does not move their authoritative timestamp.
				SimulationTime target = !heldAcrossFrames && elapsed is { } step
					? _pacing.Advance(_session.CurrentTime, step) : _session.CurrentTime;
				_session.AdvanceTo(target);
				if (_session.IsHealthy)
				{
					SynchronizeManualFlightBoundary();
					RefreshPresentation();
					return true;
				}
			}
		}
		catch (Exception error) when (!_session.IsHealthy)
		{
			GD.PrintErr($"Live session failed during a completed-boundary update: {error.GetType().Name}");
		}

		RetireUnhealthySession();
		return false;
	}

	/// <summary>
	/// Applies all disclosure-approved event notices pending at this completed
	/// boundary and retains only the latest disposable explanation for display.
	/// </summary>
	private void ApplyPendingEventPacing()
	{
		ApplicationEventPacingBatchResult? result =
			_eventPacingInbox.ApplyPendingAtBoundary(_monotonicClock.Elapsed);
		if (result is null)
		{
			return;
		}

		_lastPacingEvent = result;
		_pacingExplanation.Text = DescribePacingEvent(result);
		_pacingExplanation.Visible = true;
	}

	private void OnSelectionChanged()
	{
		_mapNavigationFocus = null;
		_inspectionUnavailable = false;
		RefreshPresentation();
	}

	private void OnMapViewChanged()
	{
		if (_mapNavigationFocus != _map.ActiveSystemId) _mapNavigationFocus = null;
		_inspectionUnavailable = false;
		RefreshPresentation();
	}

	/// <summary>
	/// Captures the current local selection as one buffered move command. A
	/// multi-selection replaces work as a group, while append stays focused-ship-only.
	/// </summary>
	private void OnDestinationRequested(
		SystemPosition destination,
		OrderPlacement placement)
	{
		GameplayCommand? command = MapSelectionCommandFactory.CreateMove(
			_map.SelectedShipIds,
			_map.FocusedShipId,
			destination,
			placement);
		if (command is null)
		{
			return;
		}

		_input.EnqueueGameplay(
			_player,
			command);
		_commandStatus = (command is MoveShipGroupCommand ? "ui.session.group_move_queued" : "ui.session.move_queued", []);
		RefreshPresentation();
	}

	/// <summary>
	/// Captures the current local selection as one buffered current-order
	/// cancellation, leaving idle members to authoritative group-cancel handling.
	/// </summary>
	private void CancelSelectedOrders()
	{
		GameplayCommand? command = CaptureSelectedOrderCancellation();
		if (command is null)
		{
			_commandStatus = ("ui.session.no_order_to_cancel", []);
			RefreshPresentation();
			return;
		}

		_input.EnqueueGameplay(
			_player,
			command);
		_commandStatus = (command is CancelShipGroupCommand ? "ui.session.group_cancel_queued" : "ui.session.cancel_queued", []);
		RefreshPresentation();
	}

	/// <summary>Uses the latest permitted selection for button availability and captures the same cancellation on activation.</summary>
	private GameplayCommand? CaptureSelectedOrderCancellation()
	{
		if (_map.FocusedShipId is not { } shipId) return null;
		ShipOrderSnapshot? current = _presentation.Selection.FocusedShip is { } focused && focused.Id == shipId
			? focused.OwnedDetail?.CurrentOrder : null;
		return MapSelectionCommandFactory.CreateCancel(_map.SelectedShipIds, shipId, current);
	}

	/// <summary>Admits the frozen FIFO in order with one route preparation pump per frame.</summary>
	private bool DrainBufferedInput(bool canPlanRoute)
	{
		while (true)
		{
			if (_groupMovePreparation is not null || _movePreparation is not null)
			{
				if (!canPlanRoute) return false;
				canPlanRoute = false;
				if (!TryCompleteRoutePreparation()) return false;
			}
			if (_boundaryInputIndex == _boundaryInputs!.Count) return true;
			BufferedApplicationInput buffered = _boundaryInputs[_boundaryInputIndex++];
			switch (buffered)
			{
				case BufferedApplicationInput.Gameplay { Command: MoveShipGroupCommand group } gameplay:
					_groupMovePreparation = _session.BeginGroupMovePreparation(gameplay.Source, group, RoutePlanning);
					_orderPlanningStatus.Show();
					break;
				case BufferedApplicationInput.Gameplay { Command: MoveShipCommand move } gameplay:
					BeginIndependentMoves(gameplay.Source, move);
					break;
				case BufferedApplicationInput.Gameplay gameplay:
					PublishGameplayResult(_session.SubmitCommand(gameplay.Source, gameplay.Command));
					break;
				case BufferedApplicationInput.Pacing pacing:
					pacing.Action.Apply(_pacing);
					SynchronizeManualFlightBoundary();
					break;
				case BufferedApplicationInput.DialoguePresentation dialogue:
					ApplyDialoguePresentationAction(dialogue.Action);
					SynchronizeManualFlightBoundary();
					break;
				case BufferedApplicationInput.ManualFlightKey flightKey:
					ApplyManualFlightKey(flightKey.Ship, flightKey.Key, flightKey.Pressed);
					break;
				default:
					throw new InvalidOperationException(
						$"Unsupported application input {buffered.GetType().Name}.");
			}
		}
	}

	/// <summary>Publishes the same feedback for synchronous commands and committed prepared orders.</summary>
	private void PublishGameplayResult(GameplayCommandRecord record)
	{
		_commandStatus = CommandOutcomeMessage(record.Result.Status, record.Envelope.Command.Kind, record.Result.RejectionCode);
		if (record.Envelope.Command is MoveShipCommand or MoveShipGroupCommand or CancelShipOrderCommand or CancelShipGroupCommand)
			AnnounceMap(UiLocalization.Text(record.Result.Status == CommandResultStatus.Accepted
				? "ui.map.order_accepted" : "ui.map.order_rejected"));
		HandleDialogueCommandResult(record);
		if (record.Envelope.Command is CollectCargoObjectCommand or CollectCargoFieldCommand or CancelShipOrderCommand or CancelShipGroupCommand)
			_cargoResultText = record.Result.Status == CommandResultStatus.Accepted
				? UiLocalization.Text("ui.cargo.accepted")
				: UiLocalization.Text("ui.cargo.rejected", ("code", record.Result.RejectionCode?.Value ?? ""));
		SynchronizeManualFlightBoundary();
	}

	/// <summary>
	/// Connects the local pacing controls and creates one preset button for each
	/// multiplier supplied by the validated running-speed ladder.
	/// </summary>
	private void ConfigurePacingControls()
	{
		GetNode<Button>("Interface/Header/Content/ViewControls/Galaxy")
			.Pressed += () =>
			{
				_map.ShowGalaxy();
				RefreshPresentation();
			};
		GetNode<Button>("Interface/Header/Content/ViewControls/Recenter")
			.Pressed += () =>
			{
				_map.Recenter();
				RefreshPresentation();
			};
		_pauseOrResume.Pressed += () => _input.EnqueuePacing(
			_pacing.IsPaused
				? new ApplicationPacingAction.Unpause()
				: new ApplicationPacingAction.Pause());
		GetNode<Button>("Interface/StatusPanel/Scroll/Margin/Content/PacingControls/Slower")
			.Pressed += () => _input.EnqueuePacing(
				new ApplicationPacingAction.DecreaseSpeed());
		GetNode<Button>("Interface/StatusPanel/Scroll/Margin/Content/PacingControls/Faster")
			.Pressed += () => _input.EnqueuePacing(
				new ApplicationPacingAction.IncreaseSpeed());

		foreach (double multiplier in _pacing.RunningSpeedMultipliers)
		{
			double capturedMultiplier = multiplier;
			var button = new Button();
			button.Pressed += () => _input.EnqueuePacing(
				new ApplicationPacingAction.SelectSpeed(capturedMultiplier));
			_pacingPresets.AddChild(button);
		}
	}

	/// <summary>
	/// Updates only client-owned pacing presentation after a completed boundary
	/// has applied every captured input action.
	/// </summary>
	private void RefreshPacingControls()
	{
		ApplicationPacingViewState pacing = ApplicationPacingViewState.Create(_pacing);
		string selected = pacing.SelectedSpeedMultiplier.ToString(UiLocalization.Culture);
		double effective = _pacing.EffectiveSpeedMultiplier;
		_pacingState.Text = pacing.IsPaused
			? UiLocalization.Text("ui.pacing.paused", ("speed", selected))
			: effective < pacing.SelectedSpeedMultiplier
				? UiLocalization.Text("ui.flight.pacing_capped", ("speed", effective.ToString(UiLocalization.Culture)),
					("selected", selected))
				: UiLocalization.Text("ui.pacing.running", ("speed", selected));
		_pauseOrResume.Text = UiLocalization.Text(pacing.IsPaused ? "ui.pacing.resume" : "ui.pacing.pause");
		int warnings = _pacingPreferences.UnavailableSpeedCapCount;
		_pacingConfiguration.Text = _pacingPreferences.StoreLoadFailure is not null
			? UiLocalization.Text("ui.pacing.defaulted")
			: warnings == 0 ? string.Empty : UiLocalization.Text("ui.pacing.cap_fallback", ("count", warnings));
		_pacingConfiguration.Visible = !string.IsNullOrEmpty(_pacingConfiguration.Text);
	}

	/// <summary>Localizes native controls from their stable purpose and rebuilds labels for the same speed ladder.</summary>
	private void LocalizeSessionHeader()
	{
		GetNode<Label>("Interface/Header/Content/Title").Text = UiLocalization.Text("ui.home.title");
		GetNode<Button>("Interface/Header/Content/ViewControls/Galaxy").Text = UiLocalization.Text("ui.map.open_galaxy");
		GetNode<Button>("Interface/Header/Content/ViewControls/Recenter").Text = UiLocalization.Text("ui.map.recenter");
		LocalizeMapPointing();
		GetNode<Button>("Interface/StatusPanel/Scroll/Margin/Content/PacingControls/Slower").Text = UiLocalization.Text("ui.pacing.slower");
		GetNode<Button>("Interface/StatusPanel/Scroll/Margin/Content/PacingControls/Faster").Text = UiLocalization.Text("ui.pacing.faster");
		for (int i = 0; i < _pacingPresets.GetChildCount(); i++)
			_pacingPresets.GetChild<Button>(i).Text = UiLocalization.Text("ui.pacing.multiplier",
				("speed", _pacing.RunningSpeedMultipliers[i].ToString(UiLocalization.Culture)));
		if (_lastPacingEvent is { } pacingEvent) _pacingExplanation.Text = DescribePacingEvent(pacingEvent);
		RefreshActivity();
	}

	/// <summary>Reads the committed view for map and inspector updates, including during group preparation.</summary>
	private void RefreshPresentation()
	{
		RefreshPacingControls();
		EntityId? focusedEntity = _map.FocusedInspectionId is { IsEntity: true } inspection
			? new EntityId(inspection.Value) : null;
		_presentation = _session.CapturePresentation(
			new GamePresentationRequest(
				_playerPrincipalId,
				_map.SelectedShipIds,
				_map.FocusedShipId,
				_factCursor,
				MaximumFactCountPerRefresh,
				_map.SelectedInspectionIds.Where(identity => identity.IsEntity).Select(identity => new EntityId(identity.Value)),
				focusedEntity));
		_map.Display(_presentation);
		RefreshManualFlightPanel();
		_cargoCollectedThisRefresh = false;
		ConsumeFacts(_presentation.Facts);
		RefreshDialogueControls(_presentation.Facts);
		RefreshCargoControls();
		RefreshMapInspection();
		RefreshDeployableControls();
		_factCursor = _presentation.NextFactCursor;

		GamePresentationWorldSnapshot snapshot = _presentation.World;
		GameObservedShipSnapshot? focused = _presentation.Selection.FocusedShip;
		GameShipSnapshot? selected = focused?.OwnedDetail;
		bool externalContact = focused is not null && selected is null;
		string order = selected?.CurrentOrder is { } current
			? DescribeOrder(current)
			: UiLocalization.Text(externalContact ? "ui.session.order_unavailable" : "ui.session.no_order");
		string motion = DescribeMotion(selected, externalContact);
		string control = selected is null
			? UiLocalization.Text(externalContact ? "ui.session.control_unavailable" : "ui.session.no_controller")
			: UiLocalization.Text("ui.session.controller", ("kind", UiLocalization.Text(selected.Control.ActiveController.Kind switch
			{
				ActorControllerKind.Player => "ui.session.controller_player",
				ActorControllerKind.Autonomous => "ui.session.controller_autonomous",
				_ => "ui.session.controller_script",
			})), ("id", selected.Control.ActiveController.Id.Value));
		string queue = externalContact ? UiLocalization.Text("ui.session.queue_unavailable")
			: UiLocalization.Text("ui.session.queue", ("count", selected?.QueuedOrders.Count ?? 0));
		string facts = _factHistoryTruncated ? UiLocalization.Text("ui.session.fact_gap")
			: UiLocalization.Text("ui.session.fact_count", ("count", _recentFacts.Count));
		_view.Text = _map.ViewDescription;
		RefreshMapPointing();

		_status.Text = UiLocalization.Text("ui.session.status",
			("time", FormatTime(snapshot.Time)), ("view", _map.ViewDescription), ("ships", snapshot.Ships.Count),
			("deployables", snapshot.Deployables.Count), ("control", control), ("queue", queue),
			("command", UiLocalization.Text(_commandStatus.Key, _commandStatus.Arguments)),
			("order", order), ("motion", motion), ("facts", facts));
	}

	/// <summary>Uses disclosed motion and velocity so sampled flight remains visible between agenda boundaries.</summary>
	private static string DescribeMotion(GameShipSnapshot? ship, bool externalContact) => ship switch
	{
		{ Motion: { } travel } => UiLocalization.Text("ui.session.moving", ("time", FormatTime(travel.ArrivesAt))),
		{ Transit: { } transit } => UiLocalization.Text("ui.session.transit", ("id", Id(transit.ConnectionId.Value)),
			("time", FormatTime(transit.ArrivesAt))),
		{ } owned when owned.Velocity != ShipVelocity.Zero => UiLocalization.Text("ui.session.in_flight"),
		{ Maneuver.CurrentPhase: not null } => UiLocalization.Text("ui.session.maneuvering"),
		_ => UiLocalization.Text(externalContact ? "ui.session.motion_observed" : "ui.session.stationary"),
	};

	/// <summary>Retains the bounded, ordered observer feed and keeps cargo feedback on the same disclosed fact stream.</summary>
	private void ConsumeFacts(GamePresentationFactReadResult facts)
	{
		TrackUnreadActivity(facts);
		if (facts.CursorGap)
		{
			_recentFacts.Clear();
			_factHistoryTruncated = true;
		}

		foreach (GamePresentationFactEnvelope fact in facts.Facts)
		{
			_recentFacts.Add(fact);
			if (fact.Fact is PlayerCargoCollectedFact collected)
			{
				_cargoCollectedThisRefresh = true;
				_cargoResultText = UiLocalization.Text("ui.cargo.collected", ("ship", Id(collected.ShipId.Value)),
					("type", CargoName(collected.DefinitionKey)), ("quantity", collected.Quantity));
			}
		}

		if (_recentFacts.Count > MaximumRecentFacts)
		{
			_recentFacts.RemoveRange(0, _recentFacts.Count - MaximumRecentFacts);
		}
		if (facts.CursorGap || facts.Facts.Count > 0) RefreshActivity();
	}

	/// <summary>
	/// Describes only the focused ship record already permitted by the immutable
	/// presentation capture; the preview does not inspect simulation owners.
	/// </summary>
	private static string DescribeInspector(GameObservedShipSnapshot ship, string systemName)
	{
		string spatial = ship.Position is { } position
			? UiLocalization.Text("ui.map.inspect_ship_position", ("system", systemName),
				("x", position.Position.X.Units), ("y", position.Position.Y.Units))
			: ship.OwnedDetail?.Transit is { } transit
				? UiLocalization.Text("ui.map.inspect_ship_transit", ("connector", transit.ConnectionId.Value),
					("time", FormatTime(transit.ArrivesAt)))
				: UiLocalization.Text("ui.map.inspect_no_position");
		string order = ship.OwnedDetail switch
		{
			{ CurrentOrder: { } current } => UiLocalization.Text("ui.map.inspect_order", ("status", OrderStatus(current.Status)),
				("destination", DescribeDestination(current.Destination))),
			{ SuspendedOrders.Count: > 0 } owned => UiLocalization.Text("ui.flight.suspended_orders", ("count", owned.SuspendedOrders.Count)),
			null => UiLocalization.Text("ui.map.inspect_ship_contact"),
			_ => UiLocalization.Text("ui.map.inspect_ship_idle"),
		};
		return UiLocalization.Text("ui.map.inspect_ship", ("id", ship.Id.Value), ("spatial", spatial), ("order", order));
	}

	/// <summary>Formats disclosed activity and reserves failure notices for orders the player issued.</summary>
	private string DescribeActivityFact(GamePresentationFactEnvelope envelope) => envelope.Fact switch
	{
		PlayerCargoCollectedFact collected => UiLocalization.Text("ui.cargo.collected", ("ship", Id(collected.ShipId.Value)),
			("type", CargoName(collected.DefinitionKey)), ("quantity", collected.Quantity)),
		ObservedCargoAppearanceFact appeared => UiLocalization.Text("ui.cargo.appeared",
			("type", CargoName(appeared.Cargo.DefinitionKey)), ("quantity", appeared.Cargo.Quantity)),
		ObservedCargoDisappearanceFact => UiLocalization.Text("ui.cargo.disappeared"),
		SensorDeployedFact deployed => UiLocalization.Text("ui.deployable.deployed", ("ship", Id(deployed.ActingShipId.Value)),
			("name", CargoName(deployed.Sensor.DefinitionKey))),
		SensorPickedUpFact pickedUp => UiLocalization.Text("ui.deployable.picked_up", ("ship", Id(pickedUp.ActingShipId.Value)),
			("name", CargoName(pickedUp.Sensor.DefinitionKey))),
		PlayerCommandOutcomeFact command => DescribeCommandOutcome(command),
		ShipOrderTransitionFact { NextStatus: ShipOrderStatus.Failed } order when order.Source == _player =>
			UiLocalization.Text("ui.activity.order_failed", ("ship", Id(order.ShipId.Value)),
				("kind", UiLocalization.Text("ui.order.kind." + order.Kind.ToString().ToLowerInvariant())),
				("reason", OrderReason(order.Reason))),
		_ => UiLocalization.Text(ActivityKindKey(envelope.Fact), ("sequence", Id(envelope.Sequence.Value))),
	};

	/// <summary>Maps the supported observation, gameplay, and dialogue facts to display messages without inspecting their causes.</summary>
	private static string ActivityKindKey(GameFact fact) => fact switch
	{
		ObservedShipChangeFact { Kind: ObservedShipChangeKind.Appeared } or EntityMaterializedFact => "ui.activity.appearance",
		ObservedShipChangeFact { Kind: ObservedShipChangeKind.Disappeared } or EntityRemovedFact => "ui.activity.disappearance",
		ObservedShipChangeFact { Kind: ObservedShipChangeKind.Departed } or ShipConnectorTransitStartedFact => "ui.activity.departure",
		ObservedShipChangeFact { Kind: ObservedShipChangeKind.Arrived } or ShipConnectorTransitCompletedFact => "ui.activity.arrival",
		ObservedShipChangeFact or ShipLocalMotionStartedFact or ShipLocalMotionEndedFact
			or ShipWaypointArrivedFact or ShipCruiseEnteredFact or ShipCruiseDroppedOutFact => "ui.activity.motion",
		ShipOrderTransitionFact => "ui.activity.order",
		ObservedSensorChangeFact or SensorDeployedFact or SensorPickedUpFact or SensorRemovedFact => "ui.activity.sensor",
		ObservedStationChangeFact or StationCreatedFact or StationRemovedFact or StationModuleChangedFact or StationModuleRemovedFact
			or StationProjectChangedFact or StationProjectCompletedFact or StationCommitmentInvalidatedFact
			or StationShipConstructionQueuedFact => "ui.activity.station",
		DialogueFact => "ui.activity.dialogue",
		StandingChangedFact or DiplomaticConditionChangedFact or RelationshipGrantIssuedFact or RelationshipGrantRevokedFact =>
			"ui.activity.relationship",
		_ => "ui.activity.update",
	};

	private static string DescribeCommandOutcome(PlayerCommandOutcomeFact command)
	{
		var message = CommandOutcomeMessage(command.Status, command.CommandKind, command.RejectionCode);
		return UiLocalization.Text(message.Key, message.Arguments);
	}

	/// <summary>Uses the same public start rejection in the status line and activity feed as in the dialogue dock.</summary>
	private static (string Key, (string Name, object Value)[] Arguments) CommandOutcomeMessage(
		CommandResultStatus status, string kind, CommandRejectionCode? rejection) => status == CommandResultStatus.Accepted
			? ("ui.session.command_accepted", [("kind", kind)])
			: kind == StartDialogueCommand.CommandKind ? ("ui.dialogue.start_unavailable", [])
				: ("ui.session.command_rejected", [("code", rejection?.Value ?? string.Empty)]);

	private static string DescribeOrder(ShipOrderSnapshot order) => UiLocalization.Text("ui.session.order",
		("status", OrderStatus(order.Status)), ("reason", OrderReason(order.Reason)),
		("destination", DescribeDestination(order.Destination)));

	private static string OrderStatus(ShipOrderStatus status) => UiLocalization.Text("ui.order.status." + status.ToString().ToLowerInvariant());

	private static string OrderReason(ShipOrderReason reason) => UiLocalization.Text("ui.order.reason." + reason.ToString().ToLowerInvariant());

	/// <summary>Formats the disclosed destination without looking up an entity outside the observation snapshot.</summary>
	private static string DescribeDestination(NavigationDestination destination) => destination switch
	{
		NavigationDestination.Position position => UiLocalization.Text("ui.map.destination_position",
			("x", position.Value.Position.X.Units), ("y", position.Value.Position.Y.Units)),
		NavigationDestination.System system => UiLocalization.Text("ui.map.destination_system", ("id", Id(system.SystemId.Value))),
		NavigationDestination.Entity entity => UiLocalization.Text("ui.map.destination_entity", ("id", Id(entity.EntityId.Value))),
		_ => UiLocalization.Text("ui.map.unavailable"),
	};

	/// <summary>Formats elapsed simulation time with a locale-aware decimal separator while retaining the clock format.</summary>
	private static string FormatTime(SimulationTime time)
	{
		TimeSpan elapsed = TimeSpan.FromMilliseconds(time.Milliseconds);
		CultureInfo culture = UiLocalization.Culture;
		return string.Format(culture, "{0:00}:{1:00}{2}{3:000}", elapsed.Minutes, elapsed.Seconds,
			culture.NumberFormat.NumberDecimalSeparator, elapsed.Milliseconds);
	}

	/// <summary>Formats the effective local pacing response and the disclosed notices that participated in it.</summary>
	private static string DescribePacingEvent(ApplicationEventPacingBatchResult result)
	{
		string summary = UiLocalization.Text(result.PacingChanged ? "ui.pacing.event_applied" : "ui.pacing.event_unchanged",
			("action", DescribePacingAction(result.EffectiveAction)));
		return result.Notices.Count == 0 ? summary : UiLocalization.Text("ui.pacing.event_summary", ("summary", summary),
			("notices", string.Join(" | ", result.Notices.Select(DescribePacingNotice))));
	}

	/// <summary>Keeps the category and subject identifiers literal while translating event participation.</summary>
	private static string DescribePacingNotice(ApplicationEventPacingNoticeResult result)
	{
		string identity = $"{result.Notice.Category.Value}/{result.Notice.Subject.Value}";
		return result.Disposition == ApplicationEventPacingNoticeDisposition.Ignored
			? UiLocalization.Text("ui.pacing.event_ignored", ("id", identity))
			: UiLocalization.Text(result.Disposition == ApplicationEventPacingNoticeDisposition.GraceSuppressed
				? "ui.pacing.event_suppressed" : "ui.pacing.event_requested",
				("id", identity), ("action", DescribePacingAction(result.Action)));
	}

	/// <summary>Presents the validated action separately from its stable policy value.</summary>
	private static string DescribePacingAction(ApplicationEventPacingAction action) => action switch
	{
		ApplicationEventPacingAction.Pause => UiLocalization.Text("ui.pacing.event_pause"),
		ApplicationEventPacingAction.Cap cap => UiLocalization.Text("ui.pacing.event_cap", ("speed", cap.Multiplier.ToString(UiLocalization.Culture))),
		_ => UiLocalization.Text("ui.pacing.event_no_change"),
	};
}
