namespace GalaxyCommand.Simulation.Factions.Planning;

/// <summary>Maintains role goals from committed owner evidence. Proposals remain inputs to ordinary request admission.</summary>
public sealed partial class PlanningGoalTracker
{
    public const int GoalsPerFactionWave = 16;

    private readonly Dictionary<PlanningGoalKey, PlanningGoalPolicyState> _policies = new();
    private readonly List<PlanningGoalClosure> _pendingClosures = [];
    private ulong _lastObjectiveId;

    /// <summary>Returns the first scheduled continuation or deadline requiring a planning boundary.</summary>
    public SimulationTime? NextEvaluationAt => _policies.Values
        .Where(state => state.Goal is not null && !IsClosed(state.Goal.Status))
        .Select(state => Earlier(state.NotBefore, state.Policy.Deadline))
        .Min();

    /// <summary>Returns the latest goal for each policy, in canonical scope order.</summary>
    public IReadOnlyList<PlanningGoalSnapshot> CaptureGoals() => Array.AsReadOnly(CanonicalKeys(_policies.Keys)
        .Select(key => _policies[key].Goal).OfType<PlanningGoalSnapshot>().ToArray());

    /// <summary>Returns the authored scopes for which owners may supply committed observations.</summary>
    public IReadOnlyList<PlanningGoalPolicy> CapturePolicies() => Array.AsReadOnly(CanonicalKeys(_policies.Keys)
        .Select(key => _policies[key].Policy).ToArray());

    internal void EnsureObjectiveFloor(ulong used) => _lastObjectiveId = Math.Max(_lastObjectiveId, used);

    /// <summary>Replaces authored policy configuration, preserving goals whose scoped policies still apply.</summary>
    public void SetPolicies(IEnumerable<PlanningGoalPolicy> policies)
    {
        ArgumentNullException.ThrowIfNull(policies);
        var configured = new Dictionary<PlanningGoalKey, PlanningGoalPolicy>();
        foreach (PlanningGoalPolicy policy in policies)
        {
            ValidatePolicy(policy);
            if (!configured.TryAdd(policy.Key, Freeze(policy)))
            {
                throw new ArgumentException("A faction may author only one role goal policy per scope.", nameof(policies));
            }
        }

        foreach (PlanningGoalKey withdrawn in CanonicalKeys(_policies.Keys.Except(configured.Keys)).ToArray())
        {
            if (_policies[withdrawn].Goal is { } goal && !IsClosed(goal.Status))
            {
                _pendingClosures.Add(new(goal.Objective, PlanningGoalStatus.Withdrawn));
            }

            _policies.Remove(withdrawn);
        }

        foreach (PlanningGoalKey key in CanonicalKeys(configured.Keys))
        {
            PlanningGoalPolicy policy = configured[key];
            if (!_policies.TryGetValue(key, out PlanningGoalPolicyState? old))
            {
                _policies.Add(key, new(policy, null, null, Quantity.Zero, false, false, null, null));
            }
            else if (!Equivalent(old.Policy, policy))
            {
                _policies[key] = old with
                {
                    Policy = policy,
                    Triggered = old.Goal is { } current && !IsClosed(current.Status) && old.Triggered,
                    Dirty = true,
                    NotBefore = null,
                };
            }
        }
    }

    /// <summary>Reconciles evidence and existing work, then evaluates a bounded, stable wave per faction.</summary>
    public PlanningGoalEvaluation Evaluate(SimulationTime now, IReadOnlyList<PlanningGoalEvidence> evidence,
        IReadOnlyList<PlanningGoalWorkEvidence> work)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(work);
        var observations = evidence.ToDictionary(item => item.Key);
        IReadOnlyDictionary<PlanningObjectiveId, Quantity> credit = CaptureCredit(work);
        var closed = new List<PlanningGoalClosure>(_pendingClosures);
        _pendingClosures.Clear();
        foreach (PlanningGoalKey key in CanonicalKeys(_policies.Keys).ToArray())
        {
            PlanningGoalPolicyState state = _policies[key];
            Quantity credited = state.Goal is { } goal ? credit.GetValueOrDefault(goal.Objective) : Quantity.Zero;
            state = Observe(state, observations.GetValueOrDefault(key) ?? state.Evidence, credited, now);
            if (TerminalAtBoundary(state, now) is { } terminal)
            {
                if (state.Goal!.Status != PlanningGoalStatus.Monitoring || terminal != PlanningGoalStatus.Completed)
                {
                    closed.Add(new(state.Goal.Objective, terminal));
                }

                state = state with
                {
                    Goal = state.Goal with
                    {
                        Status = terminal,
                        Blocker = state.Evidence!.Blocker,
                        Remaining = state.Policy.Target.Subtract(state.Evidence.Achieved.Min(state.Policy.Target)),
                        LastEvaluatedAt = now,
                    },
                    Dirty = false,
                    NotBefore = null,
                    QueuedAt = null,
                };
            }

            _policies[key] = state;
        }

        var requests = new List<InitialPlanningRequest>();
        foreach (IGrouping<PrincipalId, PlanningGoalPolicyState> faction in _policies.Values.Where(state =>
            state.Dirty && state.Goal is { } goal && !IsClosed(goal.Status) && goal.LastEvaluatedAt != now
            && (state.NotBefore is null || state.NotBefore <= now)).GroupBy(state => state.Policy.Key.Faction)
            .OrderBy(group => group.Key.Value))
        {
            PlanningGoalPolicyState[] queue = faction.OrderBy(state => state.Policy.Tier)
                .ThenBy(state => state.QueuedAt ?? now)
                .ThenByDescending(state => state.Policy.Priority)
                .ThenBy(state => state.Policy.Deadline ?? new SimulationTime(ulong.MaxValue))
                .ThenBy(state => state.Goal!.Objective.Value)
                .ToArray();

            for (int index = 0; index < queue.Length; index++)
            {
                PlanningGoalPolicyState state = queue[index];
                _policies[state.Policy.Key] = index < GoalsPerFactionWave
                    ? EvaluateGoal(state, now, requests, closed)
                    : state with { NotBefore = Continuation(now, state.Policy.RetryCadence), QueuedAt = state.QueuedAt ?? now };
            }
        }

        return new(Array.AsReadOnly(requests.ToArray()), Array.AsReadOnly(closed.ToArray()));
    }

    /// <summary>Updates one scope, starting a new identity only on a new trigger episode.</summary>
    private PlanningGoalPolicyState Observe(PlanningGoalPolicyState state, PlanningGoalEvidence? evidence,
        Quantity credit, SimulationTime now)
    {
        if (evidence is null)
        {
            return state;
        }

        bool triggered = evidence.Achieved < state.Policy.TriggerBelow;
        if ((state.Goal is null || IsClosed(state.Goal.Status)) && triggered && !state.Triggered
            && (state.Policy.Deadline is null || now <= state.Policy.Deadline))
        {
            var id = new PlanningObjectiveId(checked(++_lastObjectiveId));
            var goal = new PlanningGoalSnapshot(id, state.Policy.Key, PlanningGoalStatus.Pending,
                evidence.Blocker, state.Policy.Target.Subtract(evidence.Achieved), null);
            return state with { Goal = goal, Triggered = true, Evidence = evidence, Credited = Quantity.Zero,
                Dirty = true, NotBefore = null, QueuedAt = now };
        }

        if (state.Goal is not { } current || IsClosed(current.Status))
        {
            return state with { Evidence = evidence, Triggered = triggered, Credited = Quantity.Zero };
        }

        // Keep an already bounded continuation. Further changes belong to the same scheduled read.
        SimulationTime? next = current.LastEvaluatedAt == now && state.NotBefore is null
            ? Continuation(now, state.Policy.RetryCadence)
            : state.NotBefore;
        if (state.Evidence == evidence && state.Credited == credit)
        {
            return state.Dirty ? state with { NotBefore = next, QueuedAt = state.QueuedAt ?? now } : state;
        }

        return state with { Evidence = evidence, Credited = credit, Triggered = triggered, Dirty = true,
            NotBefore = next, QueuedAt = state.QueuedAt ?? now };
    }

    /// <summary>Credits committed achievement before requests. Pending eligible work can cover the remainder.</summary>
    private static PlanningGoalPolicyState EvaluateGoal(PlanningGoalPolicyState state, SimulationTime now,
        List<InitialPlanningRequest> requests, List<PlanningGoalClosure> closed)
    {
        PlanningGoalSnapshot goal = state.Goal!;
        PlanningGoalEvidence evidence = state.Evidence!;
        Quantity remaining = state.Policy.Target.Subtract(evidence.Achieved.Min(state.Policy.Target));
        PlanningGoalStatus status = PlanningGoalStatus.Working;
        if (remaining == Quantity.Zero)
        {
            status = state.Policy.Standing ? PlanningGoalStatus.Monitoring : PlanningGoalStatus.Completed;
            if (goal.Status != PlanningGoalStatus.Monitoring)
            {
                closed.Add(new(goal.Objective, PlanningGoalStatus.Completed));
            }
        }
        else if (goal.Status == PlanningGoalStatus.Monitoring && !state.Triggered)
        {
            status = PlanningGoalStatus.Monitoring;
        }
        else if (evidence.Blocker != PlanningGoalBlocker.None)
        {
            status = PlanningGoalStatus.Waiting;
        }
        else if (state.Credited < remaining)
        {
            requests.Add(CreateRequest(state, remaining.Subtract(state.Credited)));
        }

        return state with
        {
            Goal = goal with { Status = status, Remaining = remaining, Blocker = evidence.Blocker, LastEvaluatedAt = now },
            Dirty = false,
            NotBefore = null,
            QueuedAt = null,
        };
    }

    /// <summary>Preserves authored execution bounds when requesting only the uncovered amount.</summary>
    private static InitialPlanningRequest CreateRequest(PlanningGoalPolicyState state, Quantity needed)
    {
        PlanningGoalPolicy policy = state.Policy;
        PlanningObjectiveId id = state.Goal!.Objective;
        return new(policy.Key.Faction, Role(policy.Key.Kind), id,
            LimitWork(policy.Work, needed, policy.Deadline),
            Outcomes: [new(FormattableString.Invariant($"goal/{id.Value:D20}"), policy.Tier, policy.Deadline)],
            Alternatives: policy.Alternatives?.Select(option => LimitWork(option, needed, policy.Deadline)).ToArray());
    }

    /// <summary>Applies the goal cutoff and the work template's own earlier cutoff and batch limit.</summary>
    private static PlanningTerms LimitWork(PlanningTerms work, Quantity amount, SimulationTime? deadline) => work switch
    {
        FreightPlanningTerms freight => freight with
        {
            Quantity = freight.Quantity.Min(amount),
            LatestDelivery = Earlier(deadline, freight.LatestDelivery),
        },
        ProductionPlanningTerms production => production with
        {
            MinimumQuantity = (production.MinimumQuantity ?? new Quantity(1)).Min(amount),
            LatestCompletion = Earlier(deadline, production.LatestCompletion),
        },
        _ => throw new InvalidOperationException("Unsupported authored goal work."),
    };

    private static CouncilRole Role(PlanningGoalKind kind) => kind switch
    {
        PlanningGoalKind.PatrolCoverage => CouncilRole.Military,
        PlanningGoalKind.ProductionShortfall => CouncilRole.Industry,
        PlanningGoalKind.ReserveStock => CouncilRole.Logistics,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Counts a work identity once, using the latest eligible revision supplied by its owner.</summary>
    private static Dictionary<PlanningObjectiveId, Quantity> CaptureCredit(IEnumerable<PlanningGoalWorkEvidence> work) =>
        work.GroupBy(item => item.Objective).ToDictionary(group => group.Key, group =>
        {
            UInt128 total = group.GroupBy(item => item.Request.Id)
                .Aggregate((UInt128)0, (sum, requests) => sum + requests
                    .OrderByDescending(item => item.Request.Revision).ThenByDescending(item => item.Credited.Units)
                    .First().Credited.Units);
            return new Quantity((ulong)UInt128.Min(total, ulong.MaxValue));
        });

    /// <summary>Closes elapsed goals even when planning work for the boundary has exhausted its budget.</summary>
    private static PlanningGoalStatus? TerminalAtBoundary(PlanningGoalPolicyState state, SimulationTime now)
    {
        if (state.Goal is not { } goal || IsClosed(goal.Status) || state.Policy.Deadline is not { } deadline
            || state.Evidence is not { } evidence)
        {
            return null;
        }

        if (evidence.Achieved >= state.Policy.Target)
        {
            return now >= deadline ? PlanningGoalStatus.Completed : null;
        }

        return now >= deadline || evidence.EarliestAchievableAt > deadline ? PlanningGoalStatus.DeadlineMissed : null;
    }

    private static bool IsClosed(PlanningGoalStatus status) =>
        status is PlanningGoalStatus.Completed or PlanningGoalStatus.DeadlineMissed or PlanningGoalStatus.Withdrawn;

    private static SimulationTime? Earlier(SimulationTime? first, SimulationTime? second) =>
        first is null || second < first ? second : first;

    private static SimulationTime? Continuation(SimulationTime now, SimulationDuration cadence) =>
        now.Milliseconds == ulong.MaxValue ? null
            : new SimulationTime(now.Milliseconds + Math.Min(cadence.Milliseconds, ulong.MaxValue - now.Milliseconds));

    private static IOrderedEnumerable<PlanningGoalKey> CanonicalKeys(IEnumerable<PlanningGoalKey> keys) =>
        keys.OrderBy(key => key.Faction.Value).ThenBy(key => key.Kind).ThenBy(key => key.Scope);

    private static PlanningGoalPolicy Freeze(PlanningGoalPolicy policy) => policy with
    {
        Alternatives = policy.Alternatives is null ? null : Array.AsReadOnly(policy.Alternatives.ToArray()),
    };

    private static bool Equivalent(PlanningGoalPolicy current, PlanningGoalPolicy next) =>
        current with { Alternatives = null } == next with { Alternatives = null }
        && (current.Alternatives ?? []).SequenceEqual(next.Alternatives ?? []);

    /// <summary>Rejects invalid authored identities, thresholds, cadence, or work terms before updating goals.</summary>
    private static void ValidatePolicy(PlanningGoalPolicy policy)
    {
        if (policy.Key.Faction.Value == 0 || policy.Key.Scope == 0 || !Enum.IsDefined(policy.Key.Kind)
            || !Enum.IsDefined(policy.Tier) || policy.TriggerBelow == Quantity.Zero || policy.Target < policy.TriggerBelow
            || policy.RetryCadence.Milliseconds == 0 || !ValidWork(policy.Work)
            || policy.Alternatives?.Any(option => !ValidWork(option)) == true)
        {
            throw new ArgumentException("Goal policy requires a valid scope, target, cadence, and authorized work.", nameof(policy));
        }
    }

    private static bool ValidWork(PlanningTerms work) => work switch
    {
        FreightPlanningTerms freight => freight.DestinationInventory.Value != 0 && freight.Destination.Value != 0
            && freight.Material.Value != 0 && freight.Quantity > Quantity.Zero,
        ProductionPlanningTerms production => production.Facility.Value != 0 && production.Output.Value != 0
            && production.MinimumQuantity != Quantity.Zero,
        _ => false,
    };
}
