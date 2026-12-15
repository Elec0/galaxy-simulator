using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

public sealed partial class GameSession
{
    internal PlanningRequest ApplyFactionPlanningChange(PrincipalId faction, CouncilRole role, PlanningRequestChange change)
    {
        EnsureCanMutate();
        return _runtime.ApplyFactionPlanningChange(faction, role, change);
    }
    /// <summary>Returns committed assessment reasons and the inputs that can wake waiting requests.</summary>
    public PlanningAssessmentCheckpoint CaptureFactionPlanningAssessments()
    {
        EnsureHealthy();
        return _runtime.CaptureFactionPlanningAssessments();
    }
    /// <summary>Captures authoritative faction planning requests for simulation diagnostics.</summary>
    public IReadOnlyList<PlanningRequest> CaptureFactionPlanningRequests()
    {
        EnsureHealthy();
        return _runtime.CaptureFactionPlanningRequests();
    }

    /// <summary>Reports authoritative council decision history independently of player visibility.</summary>
    public CouncilDisputeLedgerState CaptureFactionDisputes()
    {
        EnsureHealthy();
        return _runtime.CaptureFactionDisputes();
    }

    /// <summary>Returns the current scoped goals and blockers from strategic planning.</summary>
    public IReadOnlyList<PlanningGoalSnapshot> CaptureFactionGoals()
    {
        EnsureHealthy();
        return _runtime.CaptureFactionGoals();
    }

    /// <summary>
    /// Returns a ship's effective direction under its live autonomous delegation. This is an
    /// authoritative simulation query. Player-facing views still apply observation rules.
    /// </summary>
    public IReadOnlyList<PlanningDirectionSelection> CaptureFactionDirections(ShipId ship)
    {
        EnsureHealthy();
        return _runtime.CaptureFactionDirections(ship);
    }

    /// <summary>Checks captured direction before the autonomous owner submits a normal actor command.</summary>
    internal bool CanAdmitFactionDirection(PlanningDirectionSelection selection)
    {
        EnsureHealthy();
        return _runtime.CanAdmitFactionDirection(selection);
    }
}
