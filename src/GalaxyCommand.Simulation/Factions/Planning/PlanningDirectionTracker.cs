using System.Collections.ObjectModel;

namespace GalaxyCommand.Simulation.Factions.Planning;

/// <summary>Tracks committed faction intent and links admitted assignments to their existing work owners.</summary>
internal sealed partial class PlanningDirectionTracker
{
    private readonly SortedDictionary<ulong, PlanningDirection> _directions = new();
    private readonly SortedDictionary<ulong, PlanningDirectionAdmission> _admissions = new();
    private readonly HashSet<ShipId> _admittedShips = new();
    private ulong _lastId;

    /// <summary>Publishes an authorized direction in commit order without performing a ship command.</summary>
    internal PlanningDirection Issue(
        PrincipalId faction,
        PlanningObjectiveId objective,
        PlanningDirectionTerms terms,
        IEnumerable<PlanningDirectionAuthority> recipients,
        SimulationTime? effectiveFrom = null,
        SimulationTime? expiresAt = null,
        PlanningRequestVersion? work = null)
    {
        ulong id = checked(_lastId + 1);
        var direction = new PlanningDirection(new(new(id), 1), faction, objective, FreezeTerms(terms),
            BindScope(faction, recipients), effectiveFrom, expiresAt, work, Withdrawn: false);
        ValidateDirection(direction);
        CheckCompetingAssignments(direction);
        _directions.Add(id, direction);
        _lastId = id;
        return direction;
    }

    /// <summary>Reissues direction for the same objective and invalidates proposals based on the old revision.</summary>
    internal PlanningDirection Revise(
        PlanningDirectionVersion expected,
        PlanningDirectionTerms terms,
        IEnumerable<PlanningDirectionAuthority> recipients,
        SimulationTime? effectiveFrom = null,
        SimulationTime? expiresAt = null,
        PlanningRequestVersion? work = null)
    {
        PlanningDirection previous = RequireCurrent(expected);
        PlanningDirection revised = previous with
        {
            Version = NextVersion(expected),
            Terms = FreezeTerms(terms),
            Scope = BindScope(previous.Faction, recipients),
            EffectiveFrom = effectiveFrom,
            ExpiresAt = expiresAt,
            Work = work,
        };
        ValidateDirection(revised);
        if (previous.Terms.GetType() != revised.Terms.GetType()
            || previous.Terms is PlanningAssignmentDirection && previous.Scope[0].Ship != revised.Scope[0].Ship)
        {
            throw new InvalidOperationException("An issued direction keeps its form and an assignment keeps its recipient.");
        }

        CheckCompetingAssignments(revised);
        _directions[expected.Id.Value] = revised;
        if (previous.Terms is PlanningAssignmentDirection oldAssignment
            && revised.Terms is PlanningAssignmentDirection newAssignment
            && (oldAssignment.Terms != newAssignment.Terms
                || !oldAssignment.Alternatives.SequenceEqual(newAssignment.Alternatives)
                || previous.Work?.Id != revised.Work?.Id
                || previous.Scope[0] != revised.Scope[0]))
        {
            RequestRelease(expected.Id);
        }

        return revised;
    }

    /// <summary>Withdraws pending authority while leaving an admitted order with its owning domain.</summary>
    internal PlanningDirection Withdraw(PlanningDirectionVersion expected)
    {
        PlanningDirection previous = RequireCurrent(expected);
        PlanningDirection expired = previous with { Version = NextVersion(expected), Withdrawn = true };
        _directions[expected.Id.Value] = expired;
        RequestRelease(expected.Id);
        return expired;
    }

    internal IReadOnlyList<PlanningDirection> Capture() => Array.AsReadOnly(_directions.Values.ToArray());

    /// <summary>Captures active direction under the live delegated controller and its current revision.</summary>
    internal IReadOnlyList<PlanningDirectionSelection> CaptureForShip(PlanningDirectionAuthority authority, SimulationTime now) =>
        Array.AsReadOnly(_directions.Values.Where(direction => IsApplicable(direction, authority, now))
            .Select(direction => new PlanningDirectionSelection(direction, authority.Delegation.Ship, authority.Control.Revision))
            .ToArray());

    /// <summary>Validates the exact direction, actor control, and any work revision observed during evaluation.</summary>
    internal bool CanAdmit(PlanningDirectionSelection selection, PlanningDirectionAuthority authority, SimulationTime now,
        Func<PlanningRequestVersion, bool>? isWorkCurrent = null) =>
        selection.Ship == authority.Delegation.Ship && selection.ControlRevision == authority.Control.Revision
        && _directions.TryGetValue(selection.Direction.Version.Id.Value, out PlanningDirection? current)
        && current == selection.Direction
        && IsApplicable(current, authority, now)
        && (current.Work is not { } work || isWorkCurrent?.Invoke(work) == true)
        && (current.Terms is not PlanningAssignmentDirection assignment
            || (assignment.ReviewBy is not { } due || due > now)
            && !_admittedShips.Contains(selection.Ship));

    /// <summary>Records exactly one already admitted owner reference without issuing or mutating an order.</summary>
    internal bool RecordAdmission(PlanningDirectionSelection selection, PlanningDirectionAuthority authority,
        SimulationTime now, PlanningDirectionWorkReference reference, Func<PlanningRequestVersion, bool>? isWorkCurrent = null)
    {
        if (selection.Direction.Terms is not PlanningAssignmentDirection
            || !IsValidReference(reference) || !CanAdmit(selection, authority, now, isWorkCurrent)
            || _admissions.Values.Any(admission => admission.Reference == reference))
        {
            return false;
        }

        _admissions.Add(selection.Direction.Version.Id.Value,
            new PlanningDirectionAdmission(selection.Direction.Version, selection.Ship, reference, ReleaseRequested: false));
        _admittedShips.Add(selection.Ship);
        return true;
    }

    /// <summary>Returns pending release requests without clearing the reference before the owner acknowledges it.</summary>
    internal IReadOnlyList<PlanningDirectionAdmission> CaptureReleaseRequests() =>
        Array.AsReadOnly(_admissions.Values.Where(admission => admission.ReleaseRequested).ToArray());

    /// <summary>Acknowledges completion or release only for the exact work previously admitted.</summary>
    internal bool CloseAdmission(PlanningDirectionVersion version, PlanningDirectionWorkReference reference)
    {
        if (!_admissions.TryGetValue(version.Id.Value, out PlanningDirectionAdmission? admission)
            || admission.Version != version || admission.Reference != reference)
        {
            return false;
        }

        _admissions.Remove(version.Id.Value);
        _admittedShips.Remove(admission.Ship);
        return true;
    }

    /// <summary>Expires direction at the committed time boundary and queues any required owner release.</summary>
    internal void ObserveExpiry(SimulationTime now)
    {
        foreach (PlanningDirectionVersion expired in _directions.Values
                     .Where(direction => !direction.Withdrawn && direction.ExpiresAt is { } end && end <= now)
                     .Select(direction => direction.Version).ToArray())
        {
            Withdraw(expired);
        }
    }

    /// <summary>Returns the earliest later boundary at which direction or review status can change.</summary>
    internal SimulationTime? NextBoundary(SimulationTime now) => _directions.Values
        .Where(direction => !direction.Withdrawn)
        .SelectMany(direction => new[]
            { direction.EffectiveFrom, direction.ExpiresAt, (direction.Terms as PlanningAssignmentDirection)?.ReviewBy })
        .Where(boundary => boundary > now).Min();

    private void RequestRelease(PlanningDirectionId id)
    {
        if (_admissions.TryGetValue(id.Value, out PlanningDirectionAdmission? admission))
        {
            _admissions[id.Value] = admission with { ReleaseRequested = true };
        }
    }

    private PlanningDirection RequireCurrent(PlanningDirectionVersion version) =>
        _directions.GetValueOrDefault(version.Id.Value) is { Withdrawn: false } direction && direction.Version == version
            ? direction
            : throw new InvalidOperationException("The direction revision is stale or withdrawn.");

    private static PlanningDirectionVersion NextVersion(PlanningDirectionVersion version) =>
        version with { Revision = checked(version.Revision + 1) };

    private static bool IsApplicable(PlanningDirection direction, PlanningDirectionAuthority authority, SimulationTime now) =>
        !direction.Withdrawn && direction.Faction == authority.Delegation.Faction && IsDelegatedController(authority)
        && (direction.EffectiveFrom is not { } start || start <= now)
        && (direction.ExpiresAt is not { } end || now < end)
        && direction.Scope.Any(binding => binding.Ship == authority.Delegation.Ship
            && binding.Controller == authority.Delegation.Controller);

    private static bool IsDelegatedController(PlanningDirectionAuthority authority) =>
        authority.Control.ActiveController is { Kind: ActorControllerKind.Autonomous } actor
        && actor.Id == authority.Delegation.Controller && authority.Control.TemporaryOverride is null;

    /// <summary>Verifies delegated autonomous control for every recipient and freezes stable group membership.</summary>
    private static ReadOnlyCollection<PlanningDirectionBinding> BindScope(PrincipalId faction,
        IEnumerable<PlanningDirectionAuthority> recipients)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        var binding = new SortedDictionary<ulong, PlanningDirectionBinding>();
        foreach (PlanningDirectionAuthority authority in recipients)
        {
            FactionPlanningDelegation delegation = authority.Delegation;
            if (delegation.Faction != faction || delegation.Ship.Value == 0 || !IsDelegatedController(authority))
            {
                throw new InvalidOperationException("The active actor has no valid faction planning delegation.");
            }

            if (!binding.TryAdd(delegation.Ship.Value, new PlanningDirectionBinding(delegation.Ship, delegation.Controller)))
            {
                throw new ArgumentException("A ship can occur only once in a direction's scope.", nameof(recipients));
            }
        }

        return Array.AsReadOnly(binding.Values.ToArray());
    }

    /// <summary>Requires an upstream choice between two assignments for the same binding time window.</summary>
    private void CheckCompetingAssignments(PlanningDirection direction)
    {
        if (direction.Terms is PlanningAssignmentDirection && !direction.Withdrawn
            && _directions.Values.Any(other => other.Version.Id != direction.Version.Id
                && HasCompetingAssignment(direction, other)))
        {
            throw new InvalidOperationException("A ship cannot receive competing simultaneous faction assignments.");
        }
    }

    private static bool HasCompetingAssignment(PlanningDirection direction, PlanningDirection other) =>
        !other.Withdrawn && other.Terms is PlanningAssignmentDirection && direction.Scope[0].Ship == other.Scope[0].Ship
        && (direction.ExpiresAt is not { } end || other.EffectiveFrom is not { } otherStart || otherStart < end)
        && (other.ExpiresAt is not { } otherEnd || direction.EffectiveFrom is not { } start || start < otherEnd);

    private static PlanningDirectionTerms FreezeTerms(PlanningDirectionTerms terms) => terms switch
    {
        PlanningAssignmentDirection { Alternatives: { } choices } assignment => assignment with
        {
            Alternatives = Array.AsReadOnly(choices.ToArray()),
        },
        _ => terms,
    };

    /// <summary>Rejects invalid owner identities, time windows, work bounds, and noncanonical scope.</summary>
    private static void ValidateDirection(PlanningDirection direction)
    {
        ArgumentOutOfRangeException.ThrowIfZero(direction.Version.Id.Value);
        ArgumentOutOfRangeException.ThrowIfZero(direction.Version.Revision);
        ArgumentOutOfRangeException.ThrowIfZero(direction.Faction.Value);
        ArgumentOutOfRangeException.ThrowIfZero(direction.Objective.Value);
        if (direction.Work is { } work && (work.Id.Value == 0 || work.Revision == 0)
            || direction.EffectiveFrom is { } first && direction.ExpiresAt is { } end && end <= first)
        {
            throw new ArgumentException("Direction time bounds or linked work identity are invalid.");
        }

        if (direction.Scope is not { Count: > 0 })
        {
            throw new ArgumentException("Direction needs at least one recipient.");
        }

        ulong last = 0;
        foreach (PlanningDirectionBinding recipient in direction.Scope)
        {
            if (recipient is null || recipient.Ship.Value <= last || string.IsNullOrWhiteSpace(recipient.Controller.Value))
            {
                throw new ArgumentException("Direction scope requires unique, canonical ship and controller bindings.");
            }

            last = recipient.Ship.Value;
        }

        bool valid = direction.Terms switch
        {
            PlanningPriorityDirection priority => Enum.IsDefined(priority.Work) && priority.Location?.Value != 0,
            PlanningConstraintDirection constraint => Enum.IsDefined(constraint.Work) && Enum.IsDefined(constraint.Mode)
                && constraint.Location?.Value != 0,
            PlanningAssignmentDirection assignment => direction.Scope.Count == 1
                && assignment.Alternatives is not null
                && IsValidWork(assignment.Terms) && assignment.Alternatives.All(IsValidWork)
                && (assignment.ReviewBy is not { } review || direction.EffectiveFrom is not { } start || start < review),
            _ => false,
        };
        if (!valid)
        {
            throw new ArgumentException("Direction terms are invalid for their form or scope.");
        }
    }

    private static bool IsValidWork(PlanningTerms? terms) => terms switch
    {
        FreightPlanningTerms freight => freight.DestinationInventory.Value != 0 && freight.Destination.Value != 0
            && freight.Material.Value != 0 && freight.Quantity.Units != 0 && freight.SourceInventory?.Value != 0,
        ProductionPlanningTerms production => production.Facility.Value != 0 && production.Output.Value != 0,
        _ => false,
    };

    private static bool IsValidReference(PlanningDirectionWorkReference? reference) => reference switch
    {
        PlanningDirectionWorkReference.Order order => order.Id.Value != 0,
        PlanningDirectionWorkReference.Transport transport => transport.Id.Value != 0,
        _ => false,
    };
}
