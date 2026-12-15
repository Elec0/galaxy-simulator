using System.Collections;

namespace GalaxyCommand.Simulation;

/// <summary>Immutable geometry for the selected radial route, with observable boundaries only at phase changes.</summary>
internal sealed class RadialRouteSchedule
{
    private readonly AnalyticManeuverSegment[] samples;

    /// <summary>Shares the immutable samples with the sweep and checkpoint views.</summary>
    private RadialRouteSchedule(AnalyticManeuverSegment[] samples, ManeuverScheduledPhase[] phases,
        IEnumerable<int> phaseSampleCounts)
    {
        this.samples = samples;
        Phases = Array.AsReadOnly(phases);
        Curves = new SampledInteractionCurves(samples);
        var checkpointPhases = new RadialRoutePhaseCheckpoint[phases.Length];
        int offset = 0;
        int phaseIndex = 0;
        foreach (int count in phaseSampleCounts)
        {
            checkpointPhases[phaseIndex] = new(phases[phaseIndex].Kind, new CheckpointRates(samples, offset, count));
            offset += count;
            phaseIndex++;
        }
        CheckpointPhases = Array.AsReadOnly(checkpointPhases);
    }

    internal SimulationTime EndsAt => samples[^1].EndsAt;
    internal IReadOnlyList<ManeuverScheduledPhase> Phases { get; }
    internal SampledInteractionCurves Curves { get; }
    internal IReadOnlyList<RadialRoutePhaseCheckpoint> CheckpointPhases { get; }

    /// <summary>Retains the selected live samples only when every exact join can be reproduced from the saved rates.</summary>
    internal static RadialRouteSchedule Bind(RadialRoutePlan plan)
    {
        if (plan.Phases.Count == 0 || plan.Phases[0].Samples.Count == 0 || plan.Start.Position.SystemId.Value == 0)
            throw new ArgumentException("A selected radial route requires local geometry.", nameof(plan));

        var phases = new ManeuverScheduledPhase[plan.Phases.Count];
        var samples = new AnalyticManeuverSegment[plan.Phases.Sum(phase => phase.Samples.Count)];
        SimulationTime at = plan.StartsAt;
        ShipKinematicState state = plan.Start;
        PreciseManeuverRemainder remainder = plan.Phases[0].Samples[0].StartRemainder ?? default;
        int sampleIndex = 0;
        for (int phaseIndex = 0; phaseIndex < plan.Phases.Count; phaseIndex++)
        {
            RadialRoutePhase phase = plan.Phases[phaseIndex];
            if (!IsRadialRoutePhase(phase.Kind) || phase.Samples.Count == 0)
                throw new ArgumentException("A selected radial route contains an invalid physical phase.", nameof(plan));

            SimulationTime phaseStart = at;
            foreach (AnalyticManeuverSegment sample in phase.Samples)
            {
                if (sample.StartsAt != at || sample.Start != state || (sample.StartRemainder ?? default) != remainder)
                    throw new ArgumentException("A selected radial route contains a discontinuous sample.", nameof(plan));

                // The saved rates reconstruct precise samples, including when the starting remainder is zero.
                AnalyticManeuverSegment precise = sample.StartRemainder is null ? sample with { StartRemainder = remainder } : sample;
                if (ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(precise) is not null)
                    throw new ArgumentException("A selected radial route exceeds the local coordinate envelope.", nameof(plan));

                samples[sampleIndex++] = precise;
                at = precise.EndsAt;
                (state, remainder) = precise.EvaluatePrecise(at);
            }
            phases[phaseIndex] = new ManeuverScheduledPhase(phase.Kind, phaseStart, at);
        }

        return new RadialRouteSchedule(samples, phases, plan.Phases.Select(static phase => phase.Samples.Count));
    }

    /// <summary>Enforces the complete selected schedule and propagates its exact sample rates with no planning replay.</summary>
    internal static RadialRouteSchedule Bind(ExecutableManeuverPayload.RadialRoute selected)
    {
        if (selected.Start.Position.SystemId.Value == 0 || selected.Phases.Count == 0)
            throw new ArgumentException("A selected radial route requires local geometry.", nameof(selected));

        SimulationTime at = selected.StartsAt;
        ShipKinematicState state = selected.Start;
        PreciseManeuverRemainder remainder = selected.Remainder;
        var phases = new List<ManeuverScheduledPhase>(selected.Phases.Count);
        var samples = new List<AnalyticManeuverSegment>();
        foreach (RadialRoutePhaseCheckpoint phase in selected.Phases)
        {
            if (!IsRadialRoutePhase(phase.Kind) || phase.Samples.Count == 0)
                throw new ArgumentException("A selected radial route contains an invalid physical phase.", nameof(selected));

            SimulationTime phaseStart = at;
            foreach (RadialRouteSampleCheckpoint sample in phase.Samples)
            {
                var segment = new AnalyticManeuverSegment(at, at.Add(sample.Duration), state, sample.Acceleration, sample.AngularRate)
                {
                    StartRemainder = remainder,
                };
                if (ManualFlightMotion.FindLastValidTimeBeforeEnvelopeExit(segment) is not null)
                    throw new ArgumentException("A selected radial route exceeds the local coordinate envelope.", nameof(selected));

                samples.Add(segment);
                at = segment.EndsAt;
                (state, remainder) = segment.EvaluatePrecise(at);
            }

            phases.Add(new ManeuverScheduledPhase(phase.Kind, phaseStart, at));
        }

        return new RadialRouteSchedule(samples.ToArray(), phases.ToArray(), selected.Phases.Select(static phase => phase.Samples.Count));
    }

    internal ShipKinematicState StateAt(SimulationTime time) => SampleAt(time).StateAt(time);

    /// <summary>Finds the authoritative sample without replaying the preceding course or scanning phase geometry.</summary>
    internal AnalyticManeuverSegment SampleAt(SimulationTime time)
    {
        int first = 0;
        int last = samples.Length - 1;
        while (first < last)
        {
            int middle = first + (last - first) / 2;
            if (time <= samples[middle].EndsAt)
                last = middle;
            else
                first = middle + 1;
        }

        return samples[first];
    }

    private static bool IsRadialRoutePhase(ManeuverPhaseKind kind) => kind is
        ManeuverPhaseKind.Turn or ManeuverPhaseKind.Accelerate or ManeuverPhaseKind.CappedSpeedTravel
        or ManeuverPhaseKind.CruiseTravel or ManeuverPhaseKind.CruiseDropoutBrake or ManeuverPhaseKind.ActiveBrake
        or ManeuverPhaseKind.TerminalSettle or ManeuverPhaseKind.CoastUnderPassiveDrag;

    /// <summary>Exposes the existing save instructions without retaining a second array of every sample's rates.</summary>
    private sealed class CheckpointRates(AnalyticManeuverSegment[] samples, int offset, int count)
        : IReadOnlyList<RadialRouteSampleCheckpoint>
    {
        public int Count => count;

        public RadialRouteSampleCheckpoint this[int index]
        {
            get
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)count);
                AnalyticManeuverSegment sample = samples[offset + index];
                return new(new SimulationDuration(sample.EndsAt.Milliseconds - sample.StartsAt.Milliseconds),
                    sample.Acceleration, sample.AngularRate);
            }
        }

        /// <summary>Produces the selected rates in their original wire order.</summary>
        public IEnumerator<RadialRouteSampleCheckpoint> GetEnumerator()
        {
            for (int index = 0; index < count; index++) yield return this[index];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
