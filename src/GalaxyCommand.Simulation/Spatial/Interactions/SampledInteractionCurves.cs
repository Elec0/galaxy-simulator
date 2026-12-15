using System.Collections;

namespace GalaxyCommand.Simulation;

/// <summary>Projects immutable motion samples into exact polynomials only for the geometry a reader requests.</summary>
internal sealed class SampledInteractionCurves(AnalyticManeuverSegment[] samples) : IReadOnlyList<InteractionPhaseCurve>
{
    public int Count => samples.Length;

    public InteractionPhaseCurve this[int index] => InteractionPhaseCurve.From(samples[index]);

    internal SimulationTime StartsAt(int index) => samples[index].StartsAt;

    internal SimulationTime EndsAt(int index) => samples[index].EndsAt;

    /// <summary>Enumerates derived geometry in chronological order without storing or sharing a mutable cache.</summary>
    public IEnumerator<InteractionPhaseCurve> GetEnumerator()
    {
        foreach (AnalyticManeuverSegment sample in samples)
            yield return InteractionPhaseCurve.From(sample);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
