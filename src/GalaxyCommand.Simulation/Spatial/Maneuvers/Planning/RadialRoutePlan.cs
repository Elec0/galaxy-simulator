namespace GalaxyCommand.Simulation;

/// <summary>One observable route phase and its continuous fixed-point motion samples.</summary>
internal sealed record RadialRoutePhase(ManeuverPhaseKind Kind, IReadOnlyList<AnalyticManeuverSegment> Samples);

/// <summary>A selected local route with independently evaluable geometry and no selection replay.</summary>
internal sealed record RadialRoutePlan(IReadOnlyList<RadialRoutePhase> Phases)
{
    private AnalyticManeuverSegment First => Phases[0].Samples[0];
    private AnalyticManeuverSegment Last => Phases[^1].Samples[^1];

    internal SimulationTime StartsAt => First.StartsAt;
    internal SimulationTime EndsAt => Last.EndsAt;
    internal ShipKinematicState Start => First.Start;
    internal ShipKinematicState End => Last.StateAt(EndsAt);
    internal PreciseManeuverRemainder EndRemainder => Last.EvaluatePrecise(EndsAt).Remainder;
}
