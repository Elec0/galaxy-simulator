using System.Collections.Immutable;
using System.Collections.ObjectModel;

namespace GalaxyCommand.Simulation.Factions.Planning;

public readonly record struct CouncilDisputeId(ulong Value);

public enum CouncilDisputeStatus
{
    Active,
    Dormant,
    Closed,
}

public sealed record CouncilDisputeDecision(
    SimulationTime At,
    IReadOnlyList<PlanningRequestVersion> Requests,
    IReadOnlyList<CouncilDisputeId> LinkedDisputes,
    string? SelectedOptionKey,
    IReadOnlyList<PlanningRequestVersion> SelectedRequests,
    CouncilDecisionSource Source,
    CouncilComparison Comparison,
    bool RevisionRequested,
    string? EvidenceKey,
    bool RevisionBudgetExhausted = false,
    IReadOnlyList<PlanningOptionAssessment>? Options = null);

public sealed record CouncilDisputeRecord(
    CouncilDisputeId Id,
    PrincipalId Faction,
    IReadOnlyList<PlanningRequestId> Requests,
    bool RevisionUsed,
    CouncilDisputeStatus Status,
    CouncilDisputeId? SplitFrom,
    IReadOnlyList<CouncilDisputeDecision> Decisions);

public sealed record CouncilDisputeLedgerState(ulong LastId, IReadOnlyList<CouncilDisputeRecord> Disputes);

public sealed record CouncilDisputeGroup(
    ImmutableArray<PlanningRequestId> Requests,
    ImmutableArray<CouncilDisputeId> DisputeIds);

/// <summary>Owns stable dispute identities, round use, and decision history within faction planning.</summary>
public sealed class CouncilDisputes
{
    private readonly SortedDictionary<ulong, CouncilDisputeRecord> _records = new();
    private ulong _lastId;

    /// <summary>Restores saved dispute history without allocating IDs or opening new decisions.</summary>
    public CouncilDisputes(CouncilDisputeLedgerState? state = null)
    {
        if (state is null)
            return;

        if (state.LastId != (ulong)state.Disputes.Count)
            throw new ArgumentException("The dispute allocator does not match the retained history.", nameof(state));

        foreach (CouncilDisputeRecord record in state.Disputes)
        {
            if (record.Id.Value != checked(_lastId + 1) || record.Faction.Value == 0
                || !Enum.IsDefined(record.Status) || !IsCanonical(record.Requests)
                || record.SplitFrom is { } parent
                    && (Find(parent) is not { } ancestor || ancestor.Faction != record.Faction))
                throw new ArgumentException("Dispute identities, participants, or split lineage are invalid.", nameof(state));

            _lastId = record.Id.Value;
            _records.Add(_lastId, record with
            {
                Requests = Freeze(record.Requests),
                Decisions = Freeze(record.Decisions.Select(FreezeDecision)),
            });
        }

        foreach (CouncilDisputeRecord record in _records.Values)
        {
            if (record.Decisions.Any(decision => decision.LinkedDisputes.Count == 0
                    || decision.LinkedDisputes.Any(id => Find(id)?.Faction != record.Faction)
                    || decision.Options?.Any(option => !decision.Requests.Contains(option.Version)) == true))
                throw new ArgumentException("A dispute decision has invalid linked identities.", nameof(state));
        }
    }

    public CouncilDisputeLedgerState Capture() => new(_lastId, Freeze(_records.Values));

    public CouncilDisputeRecord? Find(CouncilDisputeId id) => _records.GetValueOrDefault(id.Value);

    /// <summary>
    /// Tracks disjoint active conflicts on one faction's committed view. Continued requests carry
    /// their previous dispute identity. Linking and splitting preserve revision use for every branch.
    /// </summary>
    public ImmutableArray<CouncilDisputeGroup> Reconcile(
        PrincipalId faction,
        IEnumerable<IEnumerable<PlanningRequestId>> activeGroups,
        IEnumerable<PlanningRequestId> liveRequests)
    {
        ArgumentOutOfRangeException.ThrowIfZero(faction.Value);
        HashSet<PlanningRequestId> live = liveRequests.ToHashSet();
        PlanningRequestId[][] orderedGroups = activeGroups
            .Select(group => group.Distinct().OrderBy(request => request.Value).ToArray())
            .OrderBy(group => group.FirstOrDefault().Value)
            .ToArray();
        var byRequest = new Dictionary<PlanningRequestId, int>();
        for (int index = 0; index < orderedGroups.Length; index++)
        {
            if (orderedGroups[index].Length < 2)
                throw new ArgumentException("A council group requires competing requests.", nameof(activeGroups));

            foreach (PlanningRequestId request in orderedGroups[index])
            {
                if (request.Value == 0 || !live.Contains(request) || !byRequest.TryAdd(request, index))
                    throw new ArgumentException("Council groups must be disjoint and refer to live requests.", nameof(activeGroups));
            }
        }

        CouncilDisputeRecord[] history = _records.Values.Where(record => record.Faction == faction).ToArray();
        List<CouncilDisputeRecord>[] assignments = orderedGroups.Select(_ => new List<CouncilDisputeRecord>()).ToArray();
        foreach (CouncilDisputeRecord former in history)
            AssignContinuations(former, live, byRequest, assignments);

        var current = ImmutableArray.CreateBuilder<CouncilDisputeGroup>(orderedGroups.Length);
        for (int index = 0; index < orderedGroups.Length; index++)
            current.Add(FinalizeGroup(faction, orderedGroups[index], assignments[index]));
        return current.MoveToImmutable();
    }

    /// <summary>
    /// Records a round for every participating identity together. A spent allowance on any link
    /// prevents the round and leaves every other allowance available for a later independent choice.
    /// </summary>
    public bool TrySpendRevision(IEnumerable<CouncilDisputeId> ids)
    {
        CouncilDisputeRecord[] linked = ids.Distinct().Select(Require).ToArray();
        if (linked.Length == 0 || linked.Any(record => record.RevisionUsed || record.Status != CouncilDisputeStatus.Active))
            return false;
        if (linked.Any(record => record.Faction != linked[0].Faction))
            throw new ArgumentException("A council cannot spend revision allowance across factions.", nameof(ids));

        foreach (CouncilDisputeRecord record in linked)
            _records[record.Id.Value] = record with { RevisionUsed = true };
        return true;
    }

    /// <summary>
    /// Records exact candidate and selected request revisions once for a decision boundary.
    /// The caller provides the canonical assessment evidence used to detect material changes.
    /// </summary>
    public void RecordDecision(
        CouncilDisputeGroup group,
        SimulationTime now,
        IEnumerable<PlanningRequestVersion> exactRequests,
        CouncilDecision result,
        IEnumerable<PlanningRequestVersion>? selectedRequests = null,
        bool revisionRequested = false,
        string? evidenceKey = null,
        bool revisionBudgetExhausted = false,
        IEnumerable<PlanningOptionAssessment>? options = null)
    {
        var decision = new CouncilDisputeDecision(now, Freeze(CanonicalVersions(exactRequests)),
            Freeze(group.DisputeIds.OrderBy(id => id.Value)), result.Selected?.Key,
            Freeze(CanonicalVersions(selectedRequests ?? [])), result.Source, result.Comparison,
            revisionRequested, evidenceKey, revisionBudgetExhausted, FreezeOptions(options));
        CouncilDisputeRecord[] records = group.DisputeIds.Select(Require).ToArray();
        if (records.Any(record => record.Status != CouncilDisputeStatus.Active
                || revisionRequested && !record.RevisionUsed
                || LastDecision(record) is { } prior && prior.At > now))
            throw new InvalidOperationException("Dispute decisions require an active dispute and nondecreasing decision time.");

        foreach (CouncilDisputeRecord record in records)
        {
            if (LastDecision(record) is { } prior && Equivalent(prior, decision))
                continue;
            _records[record.Id.Value] = record with { Decisions = Freeze(record.Decisions.Append(decision)) };
        }
    }

    /// <summary>
    /// Closes a choice resolved by admitted work. The history remains available if the same live
    /// needs compete again before they close.
    /// </summary>
    public void MarkResolved(CouncilDisputeGroup group)
    {
        foreach (CouncilDisputeRecord record in group.DisputeIds.Select(Require))
            _records[record.Id.Value] = record with { Status = CouncilDisputeStatus.Closed };
    }

    /// <summary>
    /// Keeps the old ID on the largest continuing fragment and gives other fragments separate
    /// lineage records. A linked fragment can anchor a single request while its group is active.
    /// </summary>
    private void AssignContinuations(
        CouncilDisputeRecord former,
        HashSet<PlanningRequestId> live,
        Dictionary<PlanningRequestId, int> byRequest,
        List<CouncilDisputeRecord>[] assignments)
    {
        bool allStillCompete = former.Requests.Count(live.Contains) >= Math.Min(2, former.Requests.Count);
        if (former.Status == CouncilDisputeStatus.Closed && !allStillCompete)
            return;

        var fragments = former.Requests.Where(byRequest.ContainsKey)
            .GroupBy(request => byRequest[request])
            .OrderByDescending(fragment => fragment.Count())
            .ThenBy(fragment => fragment.Key)
            .ToArray();

        if (fragments.Length == 0)
        {
            var status = allStillCompete && former.Status != CouncilDisputeStatus.Closed
                ? CouncilDisputeStatus.Dormant : CouncilDisputeStatus.Closed;
            _records[former.Id.Value] = former with { Status = status };
            return;
        }

        var first = fragments[0];
        assignments[first.Key].Add(former with
        {
            Requests = Freeze(first),
            Status = CouncilDisputeStatus.Active,
        });

        foreach (var fragment in fragments.Skip(1))
            assignments[fragment.Key].Add(Allocate(former.Faction, fragment, former.RevisionUsed, former.Id));
    }

    /// <summary>Lets current linked identities retain their independent membership across a joint decision.</summary>
    private CouncilDisputeGroup FinalizeGroup(
        PrincipalId faction,
        PlanningRequestId[] requests,
        List<CouncilDisputeRecord> continuations)
    {
        if (continuations.Count == 0)
            continuations.Add(Allocate(faction, requests));

        var ordered = continuations.OrderBy(record => record.Id.Value).ToArray();
        PlanningRequestId[] newcomers = requests.Except(ordered.SelectMany(record => record.Requests)).ToArray();
        if (newcomers.Length != 0)
        {
            ordered[0] = ordered[0] with
            {
                Requests = Freeze(ordered[0].Requests.Concat(newcomers).OrderBy(request => request.Value)),
            };
        }

        foreach (CouncilDisputeRecord record in ordered)
            _records[record.Id.Value] = record;
        return new(requests.ToImmutableArray(), ordered.Select(record => record.Id).ToImmutableArray());
    }

    private CouncilDisputeRecord Allocate(
        PrincipalId faction,
        IEnumerable<PlanningRequestId> requests,
        bool revisionUsed = false,
        CouncilDisputeId? splitFrom = null) =>
        new(new(checked(++_lastId)), faction, Freeze(requests), revisionUsed, CouncilDisputeStatus.Active, splitFrom, []);

    private CouncilDisputeRecord Require(CouncilDisputeId id) =>
        Find(id) ?? throw new ArgumentException("Unknown council dispute identity.", nameof(id));

    private static CouncilDisputeDecision FreezeDecision(CouncilDisputeDecision decision) => decision with
    {
        Requests = Freeze(decision.Requests),
        LinkedDisputes = Freeze(decision.LinkedDisputes),
        SelectedRequests = Freeze(decision.SelectedRequests),
        Options = FreezeOptions(decision.Options),
    };

    private static ReadOnlyCollection<PlanningOptionAssessment>? FreezeOptions(IEnumerable<PlanningOptionAssessment>? options) =>
        options is null ? null : Freeze(options.Select(option => option with { Claims = Freeze(option.Claims) }));

    private static bool Equivalent(CouncilDisputeDecision a, CouncilDisputeDecision b) =>
        a.At == b.At && a.SelectedOptionKey == b.SelectedOptionKey && a.Source == b.Source
        && a.Comparison == b.Comparison && a.RevisionRequested == b.RevisionRequested
        && a.RevisionBudgetExhausted == b.RevisionBudgetExhausted && a.EvidenceKey == b.EvidenceKey
        && a.Requests.SequenceEqual(b.Requests) && a.LinkedDisputes.SequenceEqual(b.LinkedDisputes)
        && a.SelectedRequests.SequenceEqual(b.SelectedRequests);

    private static IEnumerable<PlanningRequestVersion> CanonicalVersions(IEnumerable<PlanningRequestVersion> values) =>
        values.Distinct().OrderBy(value => value.Id.Value).ThenBy(value => value.Revision);

    private static bool IsCanonical(IReadOnlyList<PlanningRequestId> requests) =>
        requests.Count > 0 && requests[0].Value > 0
        && requests.Zip(requests.Skip(1), (left, right) => left.Value < right.Value).All(sorted => sorted);

    private static CouncilDisputeDecision? LastDecision(CouncilDisputeRecord record) =>
        record.Decisions.Count == 0 ? null : record.Decisions[^1];

    private static ReadOnlyCollection<T> Freeze<T>(IEnumerable<T> values) => Array.AsReadOnly(values.ToArray());
}
