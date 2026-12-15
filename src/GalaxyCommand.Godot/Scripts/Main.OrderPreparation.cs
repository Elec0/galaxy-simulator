using GalaxyCommand.Client;
using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
    private const int RouteCapturesPerFrame = 8;

    // Leave capacity for the map and UI while workers solve the captured routes.
    private static readonly RoutePlanningExecution RoutePlanning = new(
        maximumWorkers: Math.Max(1, System.Environment.ProcessorCount - 1), batchSize: 4);

    private IReadOnlyList<BufferedApplicationInput>? _boundaryInputs;
    private int _boundaryInputIndex;
    private GroupMovePreparation? _groupMovePreparation;
    private MovePreparation? _movePreparation;
    private Label _orderPlanningStatus = null!;
    private bool _sessionMenuSuspendsTicks;
    private bool _clearManualFlightAfterWave;

    /// <summary>Adds one local status across normal session activation and in-place recovery.</summary>
    private void ConfigureOrderPreparationStatus()
    {
        if (IsInstanceValid(_orderPlanningStatus)) return;
        _orderPlanningStatus = new Label
        {
            Name = "OrderPlanningStatus",
            Text = UiLocalization.Text("ui.session.order_planning"),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            AccessibilityLive = AccessibilityServer.AccessibilityLiveMode.Polite,
            Visible = false,
        };
        Node parent = _status.GetParent();
        parent.AddChild(_orderPlanningStatus);
        parent.MoveChild(_orderPlanningStatus, _status.GetIndex() + 1);
    }

    /// <summary>Releases the captured FIFO and any key clear requested during it.</summary>
    private void FinishInputBoundary()
    {
        _boundaryInputs = null;
        _boundaryInputIndex = 0;
        _manualFlightClearRequested |= _clearManualFlightAfterWave;
        _clearManualFlightAfterWave = false;
        _orderPlanningStatus.Hide();
    }

    /// <summary>Disposes unpublished preparation before a failed session or its scene is retired.</summary>
    private void DiscardInputBoundary()
    {
        DiscardRoutePreparation();
        _boundaryInputs = null;
        _boundaryInputIndex = 0;
        _clearManualFlightAfterWave = false;
        _manualFlightClearRequested = false;
        _sessionMenuSuspendsTicks = false;
        _controllerDisconnectPending = false;
        _deferredSave = null;
        _input.Drain();
        if (IsInstanceValid(_orderPlanningStatus)) _orderPlanningStatus.Hide();
    }

    /// <summary>Captures a FIFO prefix whose moves can all read one completed session state.</summary>
    private void BeginIndependentMoves(CommandSource source, MoveShipCommand first)
    {
        var moves = new List<(CommandSource Source, MoveShipCommand Command)> { (source, first) };
        if (first.Destination is NavigationDestination.Position)
        {
            // A repeat requires a fresh capture after the earlier move has committed.
            var ships = new HashSet<ShipId> { first.ShipId };
            while (_boundaryInputIndex < _boundaryInputs!.Count
                && _boundaryInputs[_boundaryInputIndex] is BufferedApplicationInput.Gameplay
                    { Command: MoveShipCommand { Destination: NavigationDestination.Position } move } gameplay
                && ships.Add(move.ShipId))
            {
                moves.Add((gameplay.Source, move));
                _boundaryInputIndex++;
            }
        }
        _movePreparation = _session.BeginMovePreparation(moves, RoutePlanning);
        _orderPlanningStatus.Show();
    }

    /// <summary>Polls nonblocking work and publishes the committed results in capture order.</summary>
    private bool TryCompleteRoutePreparation()
    {
        IReadOnlyList<GameplayCommandRecord> records;
        try
        {
            if (_groupMovePreparation is { } group)
            {
                if (!group.Advance(RouteCapturesPerFrame)) return false;
                records = [group.Commit()];
            }
            else
            {
                MovePreparation moves = _movePreparation!;
                if (!moves.Advance(RouteCapturesPerFrame)) return false;
                records = moves.Commit();
            }
        }
        catch
        {
            DiscardRoutePreparation();
            throw;
        }

        DiscardRoutePreparation();
        foreach (GameplayCommandRecord record in records) PublishGameplayResult(record);
        return true;
    }

    /// <summary>Releases any session hold and cancels unpublished work.</summary>
    private void DiscardRoutePreparation()
    {
        _groupMovePreparation?.Dispose();
        _groupMovePreparation = null;
        _movePreparation?.Dispose();
        _movePreparation = null;
    }

    /// <summary>Preserves key input order when focus is lost during a frozen command wave.</summary>
    private void RequestManualFlightKeyClear()
    {
        if (_boundaryInputs is null) _manualFlightClearRequested = true;
        else _clearManualFlightAfterWave = true;
    }

    // The wave can predate the menu, so its earlier key edges keep their original meaning.
    private bool PendingInputPredatesSessionMenu => _sessionMenuSuspendsTicks && _boundaryInputs is not null;
    private bool ManualFlightModalBlocksInput => CrossSurfaceModalVisible() && !PendingInputPredatesSessionMenu;
}
