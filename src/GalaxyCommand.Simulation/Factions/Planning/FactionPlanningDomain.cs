namespace GalaxyCommand.Simulation.Factions.Planning;

/// <summary>Owns the committed identity, terms, and disposition of faction planning requests.</summary>
public sealed partial class FactionPlanningDomain
{
    private readonly SortedDictionary<ulong, PlanningRequest> _current = new();
    private readonly SortedDictionary<(ulong Id, ulong Revision), PlanningRequest> _history = new();
    private readonly Dictionary<ShipId, FactionPlanningDelegation> _delegations = new();
    private readonly Dictionary<PrincipalId, CouncilGovernment> _governments = new();
    private ulong _lastRequestId;

    internal CouncilDisputes Disputes { get; private set; } = new();

    internal PlanningGoalTracker Goals { get; private set; } = new();

    internal PlanningDirectionTracker Directions { get; private set; } = new();

    internal PlanningAssessmentTracker Assessments { get; private set; } = new();

    /// <summary>Installs explicitly authored delegation bindings before planning can issue work.</summary>
    public FactionPlanningDomain(IEnumerable<FactionPlanningDelegation>? delegations = null,
        IEnumerable<FactionGovernmentSetup>? governments = null)
    {
        foreach (FactionPlanningDelegation delegation in delegations ?? [])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(delegation.Controller.Value);
            ArgumentOutOfRangeException.ThrowIfZero(delegation.Faction.Value);
            ArgumentOutOfRangeException.ThrowIfZero(delegation.Ship.Value);
            if (!_delegations.TryAdd(delegation.Ship, delegation))
                throw new ArgumentException("A ship can have only one planning delegation.", nameof(delegations));
        }
        foreach (FactionGovernmentSetup setup in governments ?? [])
        {
            ArgumentOutOfRangeException.ThrowIfZero(setup.Faction.Value);
            ArgumentNullException.ThrowIfNull(setup.Government);
            if (!Enum.IsDefined(setup.Government.Style)
                || setup.Government.Chair is { } chair && !Enum.IsDefined(chair)
                || (setup.Government.AvailableRoles & ~CouncilRoleAvailability.All) != 0
                || !_governments.TryAdd(setup.Faction, setup.Government))
                throw new ArgumentException("Invalid or repeated faction government.", nameof(governments));
        }
    }

    internal CouncilGovernment GovernmentFor(PrincipalId faction) =>
        _governments.GetValueOrDefault(faction) ?? new CouncilGovernment();

    internal FactionPlanningDelegation? FindDelegation(ShipId ship) => _delegations.GetValueOrDefault(ship);

    internal IEnumerable<FactionPlanningDelegation> Delegations(PrincipalId faction) =>
        _delegations.Values.Where(delegation => delegation.Faction == faction)
            .OrderBy(delegation => delegation.Ship.Value);

    private readonly Dictionary<PlanningRequestId, PlanningTransportAdmission> _transportAdmissions = new();
    private readonly Dictionary<PlanningRequestId, PlanningProductionAdmission> _productionAdmissions = new();
    private readonly Dictionary<PlanningRequestId, ScheduledPlanningFreight> _scheduledFreight = new();
    private readonly Dictionary<TransportJobId, PlanningEmergencyRelease> _emergencyReleases = new();

    internal PlanningTransportAdmission? FindTransportAdmission(PlanningRequestId request) =>
        _transportAdmissions.GetValueOrDefault(request);

    internal PlanningTransportAdmission? FindTransportAdmission(TransportJobId job) =>
        _transportAdmissions.Values.FirstOrDefault(admission => admission.Job == job);

    /// <summary>Retains the exact owner admission so later revisions cannot duplicate in-flight work.</summary>
    internal void RecordTransportAdmission(PlanningRequestVersion version, TransportJobId job,
        PlanningDirectionVersion? direction = null, FactionFreightOption? forecast = null)
    {
        if (!IsCurrent(version))
            throw new InvalidOperationException("The selected request revision is no longer open.");
        _transportAdmissions[version.Id] = new(version, job, direction, forecast);
        SetDisposition(version, PlanningRequestDisposition.Admitted);
    }

    /// <summary>Closes planning's link after Transport settles the work, including any release request.</summary>
    internal void ForgetTransportAdmission(PlanningRequestId request)
    {
        if (_transportAdmissions.Remove(request, out PlanningTransportAdmission? admission))
            _emergencyReleases.Remove(admission.Job);
    }

    internal IEnumerable<PlanningTransportAdmission> TransportAdmissions() =>
        _transportAdmissions.Values.OrderBy(admission => admission.Job.Value);

    internal PlanningEmergencyRelease? FindEmergencyRelease(TransportJobId job) =>
        _emergencyReleases.GetValueOrDefault(job);

    internal void RecordEmergencyRelease(PlanningEmergencyRelease release) => _emergencyReleases[release.Job] = release;

    internal PlanningProductionAdmission? FindProductionAdmission(PlanningRequestId request) =>
        _productionAdmissions.GetValueOrDefault(request);

    /// <summary>Retains the production owner's exact admission until its completion is observed.</summary>
    internal void RecordProductionAdmission(PlanningRequestVersion version, FacilityId facility, ProductionJobId job)
    {
        if (!IsCurrent(version))
            throw new InvalidOperationException("The selected request revision is no longer open.");
        _productionAdmissions[version.Id] = new(version, facility, job);
        SetDisposition(version, PlanningRequestDisposition.Admitted);
    }

    internal void ForgetProductionAdmission(PlanningRequestId request) => _productionAdmissions.Remove(request);

    internal ScheduledPlanningFreight? FindScheduledFreight(PlanningRequestId request) =>
        _scheduledFreight.GetValueOrDefault(request);

    /// <summary>Retains a conditionally selected future step without claiming its ship or stock.</summary>
    internal void ScheduleFreight(PlanningRequestVersion version, FactionFreightOption option, TransportJobId afterJob)
    {
        if (!IsCurrent(version))
            throw new InvalidOperationException("A continuation requires a current request revision.");
        _scheduledFreight[version.Id] = new(version, option, afterJob);
        SetDisposition(version, PlanningRequestDisposition.Deferred);
    }

    internal void ForgetScheduledFreight(PlanningRequestId request) => _scheduledFreight.Remove(request);

    /// <summary>Identifies the next time alone can change a waiting request's disposition.</summary>
    internal SimulationTime? NextRequestCheck(SimulationTime now) => _current.Values
        .Where(request => CanAssess(request.Disposition))
        .SelectMany(request => new[] { request.ReviewBy, LatestWorkTime(request), FindScheduledFreight(request.Version.Id)?.Option.StartsAt })
        .Concat(_current.Values.Where(request => CanAssess(request.Disposition))
            .Select(request => Assessments.Find(request.Version)?.WakeAt))
        .Concat(_current.Values.Where(request => request.Disposition == PlanningRequestDisposition.Admitted)
            .Select(LatestWorkTime))
        .Append(Goals.NextEvaluationAt)
        .Append(Directions.NextBoundary(now))
        .Where(due => due > now)
        .Min();

    /// <summary>Uses the last open hard window across authorized alternatives.</summary>
    internal static SimulationTime? LatestWorkTime(PlanningRequest request)
    {
        SimulationTime?[] windows = request.Alternatives.Prepend(request.Terms).Select(terms => terms switch
        {
            FreightPlanningTerms freight => freight.LatestDelivery,
            ProductionPlanningTerms production => production.LatestCompletion,
            _ => null,
        }).ToArray();
        return windows.Any(due => due is null) ? null : windows.Max();
    }

    /// <summary>Captures the current revision of each request in deterministic order.</summary>
    public IReadOnlyList<PlanningRequest> CaptureRequests() => Array.AsReadOnly(_current.Values.ToArray());

    /// <summary>Returns the exact recorded revision, including superseded request terms.</summary>
    public PlanningRequest? Find(PlanningRequestVersion version) =>
        _history.GetValueOrDefault((version.Id.Value, version.Revision));

    /// <summary>Distinguishes an outstanding current revision from an obsolete or closed one.</summary>
    public bool IsCurrent(PlanningRequestVersion version) =>
        _current.TryGetValue(version.Id.Value, out PlanningRequest? request)
        && request.Version == version && CanAssess(request.Disposition);

    /// <summary>Records one distinct need and allocates its stable ID at commit.</summary>
    public PlanningRequest Submit(
        PrincipalId faction,
        CouncilRole role,
        PlanningObjectiveId objective,
        PlanningTerms terms,
        SimulationTime? reviewBy = null,
        IReadOnlyList<CouncilOutcome>? outcomes = null,
        IReadOnlyList<PlanningTerms>? alternatives = null,
        PlanningConsequence consequence = PlanningConsequence.Routine) =>
        Add(new(faction, role, objective, terms, reviewBy, outcomes, alternatives, consequence), null);

    /// <summary>Publishes a new review time for the same need and delivery terms.</summary>
    public PlanningRequest Renew(PlanningRequestVersion version, SimulationTime reviewBy)
    {
        PlanningRequest previous = RequireAmendable(version);
        return Amend(previous, previous with { ReviewBy = reviewBy });
    }

    /// <summary>Publishes changed terms for the same need without changing its identity.</summary>
    public PlanningRequest Revise(
        PlanningRequestVersion version,
        PlanningTerms terms,
        IReadOnlyList<PlanningTerms>? alternatives = null,
        IReadOnlyList<CouncilOutcome>? outcomes = null,
        PlanningConsequence? consequence = null)
    {
        PlanningRequest previous = RequireAmendable(version);
        ValidateTerms(terms);
        PlanningTerms[] nextAlternatives = alternatives?.ToArray() ?? previous.Alternatives.ToArray();
        foreach (PlanningTerms alternative in nextAlternatives)
            ValidateTerms(alternative);
        return Amend(previous, previous with
        {
            Terms = terms,
            Alternatives = Array.AsReadOnly(nextAlternatives),
            Outcomes = outcomes is null ? previous.Outcomes : Array.AsReadOnly(outcomes.ToArray()),
            Consequence = consequence ?? previous.Consequence,
        });
    }

    /// <summary>Closes a pending request and atomically links a different need to its history.</summary>
    public PlanningRequest Replace(
        PlanningRequestVersion version,
        PlanningObjectiveId objective,
        PlanningTerms terms,
        SimulationTime? reviewBy = null,
        IReadOnlyList<CouncilOutcome>? outcomes = null,
        IReadOnlyList<PlanningTerms>? alternatives = null,
        PlanningConsequence consequence = PlanningConsequence.Routine)
    {
        PlanningRequest previous = RequireAmendable(version);
        PlanningRequest replacement = Add(new(previous.Faction, previous.Role, objective,
            terms, reviewBy, outcomes, alternatives, consequence), previous.Version.Id);
        SupersedePending(previous);
        return replacement;
    }

    /// <summary>Closes the outstanding need. Admitted work retains its owning domain's lifecycle.</summary>
    public void Withdraw(PlanningRequestVersion version) =>
        SetDisposition(RequireAmendable(version).Version, PlanningRequestDisposition.Withdrawn);

    /// <summary>Applies trusted planner changes under the authority of the faction and role that own the request.</summary>
    internal PlanningRequest ApplyChange(PrincipalId faction, CouncilRole role, PlanningRequestChange change)
    {
        PlanningRequest existing = RequireAmendable(change.Version);
        if (existing.Faction != faction || existing.Role != role)
            throw new InvalidOperationException("Only the requesting faction planner can change its outstanding need.");
        switch (change)
        {
            case PlanningRequestChange.Renew renew:
                return Renew(change.Version, renew.ReviewBy);
            case PlanningRequestChange.Revise revise:
                return Revise(change.Version, revise.Terms, revise.Alternatives, revise.Outcomes, revise.Consequence);
            case PlanningRequestChange.Replace replace:
                return Replace(change.Version, replace.Objective, replace.Terms, replace.ReviewBy,
                    replace.Outcomes, replace.Alternatives, replace.Consequence);
            case PlanningRequestChange.Withdraw:
                Withdraw(change.Version);
                return Find(change.Version)!;
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }
    }

    /// <summary>Applies an assessment only to the request revision that authorized it.</summary>
    internal bool SetDisposition(PlanningRequestVersion version, PlanningRequestDisposition disposition)
    {
        if (!_current.TryGetValue(version.Id.Value, out PlanningRequest? request) || request.Version != version)
            return false;
        if (!CanAssess(disposition)) ForgetScheduledFreight(version.Id);
        Record(request with { Disposition = disposition });
        return true;
    }

    internal static bool CanAssess(PlanningRequestDisposition disposition) =>
        disposition is PlanningRequestDisposition.Pending or PlanningRequestDisposition.Blocked
            or PlanningRequestDisposition.Deferred;

    /// <summary>Validates immutable terms before allocating an authoritative request ID.</summary>
    private PlanningRequest Add(InitialPlanningRequest seed, PlanningRequestId? predecessor)
    {
        ArgumentOutOfRangeException.ThrowIfZero(seed.Faction.Value);
        ArgumentOutOfRangeException.ThrowIfZero(seed.Objective.Value);
        if (!Enum.IsDefined(seed.Role) || !Enum.IsDefined(seed.Consequence))
            throw new ArgumentOutOfRangeException(nameof(seed));
        ValidateTerms(seed.Terms);
        PlanningTerms[] alternatives = seed.Alternatives?.ToArray() ?? [];
        foreach (PlanningTerms alternative in alternatives)
            ValidateTerms(alternative);

        ulong id = checked(_lastRequestId + 1);
        var request = new PlanningRequest(new(new(id), 1), seed.Faction, seed.Role, seed.Objective,
            seed.Terms, seed.ReviewBy, predecessor, PlanningRequestDisposition.Pending,
            Array.AsReadOnly(seed.Outcomes?.ToArray() ?? []), Array.AsReadOnly(alternatives), seed.Consequence);
        Record(request);
        _lastRequestId = id;
        Goals.EnsureObjectiveFloor(seed.Objective.Value);
        return request;
    }

    /// <summary>Rejects stale mutations while allowing a closed review or failed need to be reconsidered.</summary>
    private PlanningRequest RequireAmendable(PlanningRequestVersion version)
    {
        if (!_current.TryGetValue(version.Id.Value, out PlanningRequest? request) || request.Version != version
            || request.Disposition is PlanningRequestDisposition.Satisfied or PlanningRequestDisposition.Superseded
                or PlanningRequestDisposition.Withdrawn)
            throw new InvalidOperationException("The request revision cannot be amended.");
        return request;
    }

    /// <summary>Preserves the previous revision and invalidates its pending authority.</summary>
    private PlanningRequest Amend(PlanningRequest previous, PlanningRequest updated)
    {
        PlanningRequest next = updated with
        {
            Version = previous.Version with { Revision = checked(previous.Version.Revision + 1) },
            Disposition = PlanningRequestDisposition.Pending,
        };
        SupersedePending(previous);
        Record(next);
        return next;
    }

    /// <summary>Leaves admitted and terminal revisions intact for historical inspection.</summary>
    private void SupersedePending(PlanningRequest previous)
    {
        if (CanAssess(previous.Disposition))
        {
            ForgetScheduledFreight(previous.Version.Id);
            Record(previous with { Disposition = PlanningRequestDisposition.Superseded });
        }
    }

    private void Record(PlanningRequest request)
    {
        _history[(request.Version.Id.Value, request.Version.Revision)] = request;
        _current[request.Version.Id.Value] = request;
    }

    /// <summary>Rejects invalid or unsupported typed work before it enters the request ledger.</summary>
    private static void ValidateTerms(PlanningTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        if (terms is FreightPlanningTerms { Quantity.Units: > 0 } or ProductionPlanningTerms)
            return;
        throw new ArgumentException("A request must specify valid work terms.", nameof(terms));
    }
}
