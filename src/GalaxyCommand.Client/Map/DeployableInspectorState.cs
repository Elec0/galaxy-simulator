using System.Globalization;
using GalaxyCommand.Simulation;

namespace GalaxyCommand.Client;

/// <summary>Owns the temporary placement draft and resolves commands against the latest permitted ship and target input.</summary>
internal sealed class DeployableInspectorState
{
    private sealed record Draft(ShipId Ship, ItemInstanceId Item, SystemId System, SystemPosition? Position = null);

    private DeployableActionPresentationSnapshot? _actions;
    private SystemId? _activeMap;
    private Draft? _draft;

    internal bool IsPlacing => _draft is not null;
    internal SystemPosition? Position => _draft?.Position;

    /// <summary>Discards a draft when its exact actor, item or map context can no longer be used.</summary>
    internal bool Refresh(DeployableActionPresentationSnapshot? actions, SystemId? activeMap)
    {
        _actions = actions;
        _activeMap = activeMap;
        if (_draft is not { } draft || (actions?.ShipId == draft.Ship && actions.SystemId == draft.System
            && activeMap == draft.System && Available(draft.Item))) return false;

        Cancel();
        return true;
    }

    /// <summary>Captures the exact actor and item before allowing a point to be chosen in that actor's system.</summary>
    internal bool Begin(ItemInstanceId item)
    {
        if (IsPlacing || _actions is not { } actions || _activeMap != actions.SystemId || !Available(item)) return false;
        _draft = new(actions.ShipId, item, actions.SystemId);
        return true;
    }

    /// <summary>Accepts a pointer-selected point only in the draft's system.</summary>
    internal bool SetMapPosition(SystemPosition position)
    {
        if (_draft is not { } draft || position.SystemId != draft.System) return false;
        _draft = draft with { Position = position };
        return true;
    }

    /// <summary>Uses exact signed system coordinates. Incomplete or invalid edits clear any prior point.</summary>
    internal bool SetCoordinates(string x, string y, CultureInfo culture)
    {
        if (_draft is not { } draft) return false;
        SystemPosition? position = null;
        if (long.TryParse(x, NumberStyles.Integer, culture, out long xUnits)
            && long.TryParse(y, NumberStyles.Integer, culture, out long yUnits))
            position = new(draft.System, new(new(xUnits), new(yUnits)));
        _draft = draft with { Position = position };
        return position.HasValue;
    }

    internal void Cancel() => _draft = null;

    /// <summary>Consumes a complete draft once, returning immutable input for the application's command buffer.</summary>
    internal DeploySensorCommand? Confirm(OrderPlacement placement)
    {
        if (_draft is not { Position: { } position } draft) return null;
        var command = new DeploySensorCommand(draft.Ship, draft.Item, position, placement);
        Cancel();
        return command;
    }

    /// <summary>Requires a target the focused actor can currently attempt to retrieve, with no draft in progress.</summary>
    internal bool CanPickup(EntityId? target) => !IsPlacing && target is { } id
        && _actions?.EligiblePickupTargetIds.Contains(id) == true;

    /// <summary>Captures the eligible inspected entity and the focused actor without replacing local selection.</summary>
    internal PickupSensorCommand? Pickup(EntityId? target, OrderPlacement placement) =>
        CanPickup(target) ? new(_actions!.ShipId, target!.Value, placement) : null;

    private bool Available(ItemInstanceId item) => _actions?.AvailableItems.Any(candidate => candidate.ItemId == item) == true;
}
