using System.Collections.ObjectModel;

namespace GalaxyCommand.Simulation.Factions.Planning;

/// <summary>Retains the evidence that can wake a blocked or deferred faction request.</summary>
public sealed class PlanningAssessmentTracker
{
    private readonly SortedDictionary<(ulong Id, ulong Revision), PlanningAssessment> _history = new();
    private readonly Dictionary<PlanningRequestId, PlanningAssessment> _latest = new();

    /// <summary>Restores canonical assessment history without scheduling work or counting a new evaluation.</summary>
    public PlanningAssessmentTracker(PlanningAssessmentCheckpoint? saved = null)
    {
        if (saved is null)
            return;

        (ulong Id, ulong Revision) previous = default;
        foreach (PlanningAssessment value in saved.Assessments)
        {
            var key = Key(value.Version);
            if (key.CompareTo(previous) <= 0 || !value.Dependencies.SequenceEqual(Canonicalize(value.Dependencies))
                || !Record(value))
                throw new ArgumentException("Assessment history must be canonical and preserve revision time.", nameof(saved));
            previous = key;
        }
    }

    /// <summary>Returns the latest recorded evidence for the exact version, including historical revisions.</summary>
    public PlanningAssessment? Find(PlanningRequestVersion version) => _history.GetValueOrDefault(Key(version));

    /// <summary>
    /// Allows a new request revision or a material owner change to wake work. Same-boundary
    /// changes are coalesced, and an explicit future wake can proceed with identical owner facts.
    /// </summary>
    public bool CanAssess(PlanningRequestVersion version, SimulationTime now, IEnumerable<PlanningDependency> dependencies)
    {
        ValidateVersion(version);
        if (!_latest.TryGetValue(version.Id, out PlanningAssessment? prior))
            return true;

        if (version.Revision < prior.Version.Revision || now < prior.AssessedAt)
            return false;
        if (version.Revision > prior.Version.Revision)
            return true;
        if (now == prior.AssessedAt)
            return false;
        if (prior.WakeAt is { } wake && now >= wake)
            return true;

        return !prior.Dependencies.SequenceEqual(Canonicalize(dependencies));
    }

    /// <summary>
    /// Commits a final assessment once per timestamp and exact revision. Stale evaluations leave
    /// the previous assessment and its wake conditions intact.
    /// </summary>
    public bool Record(PlanningAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        ValidateVersion(assessment.Version);
        if (!Enum.IsDefined(assessment.Blocker))
            throw new ArgumentException("Assessment blocker is invalid.", nameof(assessment));
        if (assessment.WakeAt is { } wake && wake <= assessment.AssessedAt)
            throw new ArgumentException("An assessment wake must be after its decision timestamp.", nameof(assessment));

        if (_latest.TryGetValue(assessment.Version.Id, out PlanningAssessment? previous)
            && (assessment.Version.Revision < previous.Version.Revision || assessment.AssessedAt < previous.AssessedAt
                || assessment.Version == previous.Version && assessment.AssessedAt == previous.AssessedAt))
            return false;

        var options = assessment.Options?.Select(option => option with
        {
            Claims = Array.AsReadOnly(option.Claims.ToArray()),
        }).ToArray();
        if (options?.Any(option => option.Version != assessment.Version) == true)
            throw new ArgumentException("An option must name the request revision assessed.", nameof(assessment));
        PlanningAssessment saved = assessment with
        {
            Dependencies = Canonicalize(assessment.Dependencies),
            Options = options is null ? null : Array.AsReadOnly(options),
        };
        _history[Key(saved.Version)] = saved;
        _latest[saved.Version.Id] = saved;
        return true;
    }

    /// <summary>Captures evidence in request identity and revision order for deterministic saves.</summary>
    public PlanningAssessmentCheckpoint Capture() => new(Array.AsReadOnly(_history.Values.ToArray()));

    /// <summary>Rejects sentinel identifiers that cannot name a committed request revision.</summary>
    private static void ValidateVersion(PlanningRequestVersion version)
    {
        ArgumentOutOfRangeException.ThrowIfZero(version.Id.Value);
        ArgumentOutOfRangeException.ThrowIfZero(version.Revision);
    }

    private static (ulong Id, ulong Revision) Key(PlanningRequestVersion version) => (version.Id.Value, version.Revision);

    /// <summary>
    /// Normalizes owner facts independently of their discovery order. Identical duplicates are
    /// harmless, while conflicting values cannot represent a single committed boundary.
    /// </summary>
    private static ReadOnlyCollection<PlanningDependency> Canonicalize(IEnumerable<PlanningDependency> dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        var result = new List<PlanningDependency>();
        foreach (PlanningDependency item in dependencies.OrderBy(item => item.Key.Kind)
                     .ThenBy(item => item.Key.OwnerKey).ThenBy(item => item.Key.SubjectKey))
        {
            if (!Enum.IsDefined(item.Key.Kind))
                throw new ArgumentException("Assessment dependency kind is invalid.", nameof(dependencies));
            if (result.Count != 0 && result[^1].Key == item.Key)
            {
                if (result[^1].Value != item.Value)
                    throw new ArgumentException("One dependency has conflicting values.", nameof(dependencies));
                continue;
            }

            result.Add(item);
        }

        return result.AsReadOnly();
    }
}
