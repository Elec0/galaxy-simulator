namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    /// <summary>Checks retained per-ship decisions and the exact agenda envelope before restoring cargo selection.</summary>
    private static CheckpointValidationFailure? ValidateAutonomousCargoSelection(GameSessionRuntimeCheckpoint checkpoint)
    {
        const string path = "$.checkpoint.autonomousCargoSelection";
        EventAgendaCheckpoint<GameEvent> agenda = checkpoint.Engine.Agenda;
        ScheduledEvent<GameEvent>[] events = agenda.PendingEvents.Where(item => item.Payload is GameEvent.AutonomousCargoSelection).ToArray();
        AutonomousCargoSelectionCheckpoint? selection = checkpoint.AutonomousCargoSelection;
        if (selection?.Wake is { } wake
            ? events.Length != 1 || events[0].Key != wake || events[0].Generation != default
                || wake.Phase != EventPhase.Decision || wake.Timestamp < agenda.CurrentTime
                || wake.Timestamp.Milliseconds - agenda.CurrentTime.Milliseconds > 1
            : events.Length != 0)
            return new(path + ".wake", "Autonomous cargo selection must own its exact Decision envelope.");

        if (selection is null) return null;
        if (selection.Ships is null) return new(path + ".ships", "Autonomous cargo ship decisions are required.");

        Dictionary<ShipId, ConstructionDesignId> live = checkpoint.Lifecycle.LiveShips
            .ToDictionary(ship => ship!.ShipId, ship => ship!.DesignId);
        HashSet<ConstructionDesignId> optedIn = (checkpoint.RuntimePolicies.ShipDefinitions ?? [])
            .Where(design => design?.AutonomousCargoCollection == true).Select(design => design!.Id).ToHashSet();
        Dictionary<ShipOrderId, (ShipId Ship, ShipOrderCheckpoint Order)>? retainedOrders = null;
        var commitments = new HashSet<ShipOrderId>();
        ulong previousShip = 0;
        for (int index = 0; index < selection.Ships.Count; index++)
        {
            AutonomousCargoShipCheckpoint? ship = selection.Ships[index];
            string shipPath = $"{path}.ships[{index}]";
            if (ship is null || ship.Ship.Value <= previousShip || !live.TryGetValue(ship.Ship, out ConstructionDesignId design))
                return new(shipPath + ".ship", "Autonomous cargo decisions must refer to distinct live ships in stable identity order.");

            if (!Enum.IsDefined(ship.Reason) || ship.Offset < 0)
                return new(shipPath, "Autonomous cargo decision state is invalid.");
            if (ship.ContinueAt is { } due
                ? ship.Offset == 0 || ship.Commitment is not null || ship.Reason != AutonomousCargoWaitReason.Searching
                    || due < agenda.CurrentTime || due.Milliseconds - agenda.CurrentTime.Milliseconds > 1
                    || selection.Wake is not { } nextWake || nextWake.Timestamp > due
                : ship.Offset != 0 || ship.Reason == AutonomousCargoWaitReason.Searching)
                return new(shipPath + ".continueAt", "A cargo search cursor must have a reachable Decision boundary.");
            if (!optedIn.Contains(design))
                return new(shipPath + ".ship", "Autonomous cargo decisions require an opted-in ship definition.");
            if (ship.Reason == AutonomousCargoWaitReason.Collecting && ship.Commitment is null
                || ship.Commitment is not null && ship.Reason is not (AutonomousCargoWaitReason.Collecting or AutonomousCargoWaitReason.ControllerUnavailable))
                return new(shipPath + ".commitment", "A cargo commitment must belong to a collecting or temporarily overridden ship.");
            if (ship.Commitment is { } commitment)
            {
                retainedOrders ??= RetainedCargoSelectionOrders(checkpoint.Orders);
                // Terminal history can be replaced before the next Decision wave clears the reference.
                if (commitment.Value == 0 || !commitments.Add(commitment)
                    || checkpoint.Orders.OrderIds.NextValue is { } nextOrder && commitment.Value >= nextOrder
                    || (retainedOrders.TryGetValue(commitment, out var retained)
                        ? retained.Ship != ship.Ship || retained.Order.Kind != ShipOrderKind.CollectCargoObject
                            || retained.Order.Source?.Kind != CommandSourceKind.Autonomous
                        : selection.Wake is null))
                    return new(shipPath + ".commitment", "Autonomous cargo work must reference its own allocated cargo order.");
            }

            previousShip = ship.Ship.Value;
        }

        return checkpoint.Cargo is null
            ? new(path, "Autonomous cargo selection requires cargo collection authority.")
            : null;
    }

    /// <summary>Indexes retained active, queued, suspended, and terminal orders by their allocated identity.</summary>
    private static Dictionary<ShipOrderId, (ShipId Ship, ShipOrderCheckpoint Order)> RetainedCargoSelectionOrders(
        ShipOrderCoordinatorCheckpoint checkpoint)
    {
        var orders = new Dictionary<ShipOrderId, (ShipId Ship, ShipOrderCheckpoint Order)>();
        foreach (ShipActorOrdersCheckpoint? actor in checkpoint.Actors)
        {
            AddWorkSet(actor!.ShipId, actor.Base);
            AddWorkSet(actor.ShipId, actor.Override);
        }

        return orders;

        void AddWorkSet(ShipId ship, ShipOrderWorkSetCheckpoint? work)
        {
            if (work is null) return;
            if (work.Active is { } active) orders.Add(active.Id, (ship, active));
            foreach (ShipOrderCheckpoint? queued in work.Queue) orders.Add(queued!.Id, (ship, queued));
            if (work.LastTerminal is { } terminal) orders.Add(terminal.Id, (ship, terminal));
        }
    }
}
