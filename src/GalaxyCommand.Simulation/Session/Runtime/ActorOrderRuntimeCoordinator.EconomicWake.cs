namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    private EventKey? _economicWake;

    /// <summary>Queues an idle Decision boundary when a command can change retained economic work or free an autonomous freighter.</summary>
    private bool CommandNeedsEconomicWake(GameplayCommand command) => command switch
    {
        EnqueueStationShipCommand or SetStationModuleEnabledCommand
            or ControlStationProjectCommand { Action: StationProjectAction.Cancel } => true,
        EndScriptedOverrideCommand end => CanWakeFreightMatching(end.ShipId, afterOverride: true),
        ReleaseManualFlightControlCommand release when IsManualFlightShip(release.ShipId) => CanWakeFreightMatching(release.ShipId, afterOverride: true),
        TakeManualFlightControlCommand take when _manualFlight is { } flight && flight.ShipId != take.ShipId
            => CanWakeFreightMatching(flight.ShipId, afterOverride: true),
        CancelShipOrderCommand cancel => CanWakeFreightMatching(cancel.ShipId) && _orders.IsActive(cancel.ShipId, cancel.OrderId),
        CancelShipGroupCommand group => group.ShipIds.Any(ship => CanWakeFreightMatching(ship) && _orders.HasActive(ship)),
        _ => false,
    };

    /// <summary>Checks whether an availability change could free a freighter under the resulting controller.</summary>
    private bool CanWakeFreightMatching(ShipId ship, bool afterOverride = false) =>
        _economy?.HasUnassignedFreighter(ship) == true
        && _control.Contains(ship)
        && (afterOverride ? _control.Capture(ship).BaseController : _control.Capture(ship).ActiveController).Kind
            == ActorControllerKind.Autonomous;

    /// <summary>Only a current inbound order's removal can free the ship for freight.</summary>
    private bool TargetRemovalCanWakeFreight(IEnumerable<TargetedShipOrder> inbound) =>
        inbound.Any(target => target.WasCurrentActive && CanWakeFreightMatching(target.ShipId));

    /// <summary>Reports exact new agenda demand without allocating, including reuse of an already admitted wake.</summary>
    private int EconomicWakeCreationCapacity()
    {
        if (_economy is null || _agenda.CurrentPhase is not null) return 0;
        var wake = new GameEvent.EconomicReevaluation();
        int pending = _agenda.CountPending(_agenda.CurrentTime, EventPhase.Decision, new(0), wake);
        if (_economicWake is { } retained && pending == 1
            && _agenda.CheckCancellation(retained, new(0), wake) == AgendaCancellationCheck.Matches) return 0;
        if (pending != 0 || _economicWake is not null)
            throw new InvalidOperationException("The economic owner's exact pending wake changed.");
        return 1;
    }

    /// <summary>Rejects exhausted wake identity capacity before the corresponding command or inventory owner changes.</summary>
    private bool CanRequestEconomicReevaluation()
    {
        try { _agenda.EnsureCreationCapacity(EconomicWakeCreationCapacity()); return true; }
        catch (OverflowException) { return false; }
    }

    /// <summary>Applies already admitted wake capacity before other follow-up agenda producers run.</summary>
    private void RequestEconomicReevaluation()
    {
        if (EconomicWakeCreationCapacity() == 0) return;
        _economicWake = _agenda.Schedule(_agenda.CurrentTime, EventPhase.Decision, new(0), new GameEvent.EconomicReevaluation());
    }
}
