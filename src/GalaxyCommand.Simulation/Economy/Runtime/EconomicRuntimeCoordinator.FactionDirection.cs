using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation;

public sealed partial class EconomicRuntimeCoordinator
{
    internal Func<ShipId, bool>? CanStartAutonomousFreight { get; set; }

    /// <summary>Applies fresh availability in addition to delegation without changing release authority for admitted trips.</summary>
    private bool CanMatchFactionFreight(FactionPlanningDelegation delegation) =>
        CanControlFactionFreighter?.Invoke(delegation) == true
        && CanStartAutonomousFreight?.Invoke(delegation.Ship) != false;

    /// <summary>Applies binding direction and scope before treating a freighter as available to a plan.</summary>
    private bool DirectionAllowsFreight(FactionPlanningDomain planning, PlanningRequest request,
        FactionFreightOption option, SimulationTime now)
    {
        if (CaptureFactionDirectionAuthority?.Invoke(option.ShipId) is not { } authority)
            return false;
        foreach (PlanningDirectionSelection selection in planning.Directions.CaptureForShip(authority, now))
        {
            switch (selection.Direction.Terms)
            {
                case PlanningConstraintDirection constraint:
                    if (!ConstraintAllowsFreight(constraint, option.Request.DestinationLocationId))
                        return false;
                    break;
                case PlanningAssignmentDirection assignment:
                    if (selection.Direction.Faction != request.Faction || selection.Direction.Objective != request.Objective
                        || !MatchesFreightAssignment(option.Request, assignment)
                        || !planning.Directions.CanAdmit(selection, authority, now, planning.IsCurrent))
                        return false;
                    break;
            }
        }
        return true;
    }

    /// <summary>Fresh session matches require idle autonomy and must honor delegated direction. Transport owns existing retries.</summary>
    private bool CanMatchOrdinaryFreight(ShipId ship, LocationId destination, SimulationTime now)
    {
        if (CanStartAutonomousFreight?.Invoke(ship) == false)
            return false;
        if (Planning is not { } planning || planning.FindDelegation(ship) is not { } delegation)
            return true;
        if (CanControlFactionFreighter?.Invoke(delegation) != true
            || CaptureFactionDirectionAuthority?.Invoke(ship) is not { } authority)
            return false;

        return planning.Directions.CaptureForShip(authority, now).All(selection => selection.Direction.Terms switch
        {
            PlanningAssignmentDirection => false,
            PlanningConstraintDirection constraint => ConstraintAllowsFreight(constraint, destination),
            _ => true,
        });
    }

    private static bool ConstraintAllowsFreight(PlanningConstraintDirection constraint, LocationId destination)
    {
        bool matches = constraint.Work == PlanningWorkKind.Freight
            && (constraint.Location is null || constraint.Location == destination);
        return matches != (constraint.Mode == PlanningConstraintMode.Prohibit);
    }

    /// <summary>Checks the exact delivery against the assignment's explicitly permitted terms.</summary>
    private static bool MatchesFreightAssignment(FactionFreightRequest freight, PlanningAssignmentDirection assignment) =>
        assignment.Alternatives.Prepend(assignment.Terms).OfType<FreightPlanningTerms>().Any(terms =>
            terms.DestinationInventory == freight.DestinationInventoryId && terms.Destination == freight.DestinationLocationId
            && terms.Material == freight.MaterialId && terms.Quantity >= freight.Quantity
            && (terms.SourceInventory is null || terms.SourceInventory == freight.RequiredSourceInventoryId));

    /// <summary>Publishes the admitted transport assignment without giving Planning control of its order.</summary>
    private PlanningDirectionVersion PublishAdmittedFreightDirection(FactionPlanningDomain planning, PlanningBid bid,
        TransportJobId job, SimulationTime now)
    {
        PlanningDirectionAuthority authority = CaptureFactionDirectionAuthority!(bid.Freight!.ShipId)!;
        PlanningDirectionSelection? existing = planning.Directions.CaptureForShip(authority, now)
            .FirstOrDefault(selection => selection.Direction.Terms is PlanningAssignmentDirection);
        if (existing is null)
        {
            FactionFreightRequest actual = bid.Freight.Request;
            var terms = new FreightPlanningTerms(actual.DestinationInventoryId, actual.DestinationLocationId,
                actual.MaterialId, actual.Quantity, actual.LatestDelivery, actual.RequiredSourceInventoryId);
            PlanningDirection issued = planning.Directions.Issue(bid.Request.Faction, bid.Request.Objective,
                new PlanningAssignmentDirection(terms, bid.Request.Alternatives), [authority], now,
                work: bid.Request.Version);
            existing = new PlanningDirectionSelection(issued, authority.Delegation.Ship, authority.Control.Revision);
        }

        if (!planning.Directions.RecordAdmission(existing, authority, now,
                new PlanningDirectionWorkReference.Transport(job), planning.IsCurrent))
            throw new InvalidOperationException("The selected direction changed after the transport owner preflight.");
        return existing.Direction.Version;
    }

    /// <summary>Closes the direction link only after Transport reports completion or release.</summary>
    private static void CloseFreightDirection(FactionPlanningDomain planning, PlanningTransportAdmission admission)
    {
        if (admission.Direction is not { } version
            || !planning.Directions.CloseAdmission(version, new PlanningDirectionWorkReference.Transport(admission.Job)))
            return;
        PlanningDirection? direction = planning.Directions.Capture()
            .FirstOrDefault(item => item.Version == version && !item.Withdrawn);
        if (direction is not null)
            planning.Directions.Withdraw(direction.Version);
    }
}
