using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

internal sealed partial class ActorOrderRuntimeCoordinator
{
    /// <summary>Commits a trusted planner edit before the next economic decision, with wake capacity reserved first.</summary>
    internal PlanningRequest ApplyFactionPlanningChange(PrincipalId faction, CouncilRole role, PlanningRequestChange change)
    {
        if (_economy is null || !CanRequestEconomicReevaluation())
            throw new InvalidOperationException("Faction planning changes require an economy decision boundary.");
        PlanningRequest result = _economy.Planning.ApplyChange(faction, role, change);
        RequestEconomicReevaluation();
        return result;
    }
    internal PlanningAssessmentCheckpoint CaptureFactionPlanningAssessments() =>
        _economy?.Planning.Assessments.Capture() ?? new([]);
    private EventKey? _factionPlanningWake;

    internal IReadOnlyList<PlanningRequest> CaptureFactionPlanningRequests() =>
        _economy?.Planning.CaptureRequests() ?? [];

    internal CouncilDisputeLedgerState CaptureFactionDisputes() =>
        _economy?.Planning.Disputes.Capture() ?? new(0, []);

    internal IReadOnlyList<PlanningGoalSnapshot> CaptureFactionGoals() =>
        _economy?.Planning.Goals.CaptureGoals() ?? [];

    /// <summary>Projects direction only for a ship whose current autonomy still authorizes it.</summary>
    internal IReadOnlyList<PlanningDirectionSelection> CaptureFactionDirections(ShipId ship) =>
        CaptureFactionDirectionAuthority(ship) is { } authority
            ? _economy!.Planning.Directions.CaptureForShip(authority, CurrentTime)
            : [];

    /// <summary>Rechecks the active actor revision and any referenced planning work before admission.</summary>
    internal bool CanAdmitFactionDirection(PlanningDirectionSelection selection) =>
        CaptureFactionDirectionAuthority(selection.Ship) is { } authority
        && _economy!.Planning.Directions.CanAdmit(selection, authority, CurrentTime, _economy.Planning.IsCurrent);

    /// <summary>Resolves explicit delegation against current ownership and active control.</summary>
    private PlanningDirectionAuthority? CaptureFactionDirectionAuthority(ShipId ship)
    {
        if (_economy?.Planning.FindDelegation(ship) is not { } delegation
            || _lifecycle.GetShip(ship)?.PrincipalId != delegation.Faction || !_control.Contains(ship))
        {
            return null;
        }

        ActorControlSnapshot control = _control.Capture(ship);
        return control.ActiveController.Kind == ActorControllerKind.Autonomous && control.ActiveController.Id == delegation.Controller
            ? new(delegation, control)
            : null;
    }

    /// <summary>Initial direction uses the same live delegation check as runtime publication.</summary>
    private void PublishInitialFactionDirections(IReadOnlyList<InitialPlanningDirection> seeds)
    {
        if (_economy is not { } economy)
        {
            return;
        }

        foreach (InitialPlanningDirection seed in seeds)
        {
            economy.Planning.Directions.Issue(seed.Faction, seed.Objective, seed.Terms,
                seed.Recipients.Select(ship => CaptureFactionDirectionAuthority(ship)
                    ?? throw new InvalidOperationException("An authored direction recipient has no active planning delegation.")),
                seed.EffectiveFrom, seed.ExpiresAt);
        }
    }

    /// <summary>New freight work needs an active autonomous controller free of ship orders and independently controlled motion.</summary>
    private bool CanStartAutonomousFreight(ShipId ship) =>
        _control.Contains(ship)
        && _control.Capture(ship).ActiveController.Kind == ActorControllerKind.Autonomous
        && !_orders.HasActive(ship)
        && _movement.GetState(ship) is ShipSpatialState.AtPosition;

    /// <summary>Resolves the existing faction authority used for admission and owner-approved release requests.</summary>
    private bool CanUseFactionFreighter(FactionPlanningDelegation delegation) =>
        CaptureFactionDirectionAuthority(delegation.Ship)?.Delegation == delegation && !_orders.HasActive(delegation.Ship);

    /// <summary>Retains only the earliest planning-time boundary, after physical events at that time.</summary>
    private void RefreshFactionPlanningWake(SimulationTime now)
    {
        SimulationTime? next = _economy?.Planning.NextRequestCheck(now);
        var wake = new GameEvent.FactionPlanningReevaluation();
        EventGeneration generation = new(0);
        if (_factionPlanningWake is { } existing)
        {
            if (existing.Timestamp == now || existing.Timestamp == next) return;
            if (next is not null) _agenda.EnsureCreationCapacity(1);
            if (!_agenda.TryCancelExact(existing, generation, wake))
                throw new InvalidOperationException("The faction planning wake changed before cancellation.");
            _factionPlanningWake = null;
        }
        if (next is { } due)
            _factionPlanningWake = _agenda.Schedule(due, EventPhase.Decision, generation, wake);
    }
}
