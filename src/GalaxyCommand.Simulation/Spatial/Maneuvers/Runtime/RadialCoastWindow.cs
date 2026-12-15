namespace GalaxyCommand.Simulation;

/// <summary>Holds a bounded forecast of ordinary drag with the exact sampled geometry used in manual flight.</summary>
internal sealed class RadialCoastWindow
{
    private const int MaximumSamples = 1_200;
    private static readonly SimulationDuration SampleDuration = new(50);
    private readonly AnalyticManeuverSegment[] samples;
    private readonly ShipKinematicState endState;

    private RadialCoastWindow(AnalyticManeuverSegment[] samples,
        ShipKinematicState endState, PreciseManeuverRemainder endRemainder)
    {
        this.samples = samples;
        this.endState = endState;
        EndRemainder = endRemainder;
        Curves = new SampledInteractionCurves(samples);
    }

    internal SimulationTime EndsAt => samples[^1].EndsAt;
    internal PreciseManeuverRemainder EndRemainder { get; }
    internal bool Settled => endState.Velocity == ShipVelocity.Zero;
    internal SampledInteractionCurves Curves { get; }

    /// <summary>Regenerates exact curves from the retained starting state and drag calibration, without choosing a maneuver.</summary>
    internal static RadialCoastWindow Sample(ExecutableManeuverPayload.RadialCoast coast)
    {
        if (coast.Start.Velocity == ShipVelocity.Zero || coast.Start.Position.SystemId.Value == 0)
            throw new ArgumentException("A radial coast must start with local motion.", nameof(coast));

        var profile = new RadialDragProfile(coast.StockForwardThrust,
            coast.LowSpeedDrag == 0 ? default : new ManeuverAcceleration(coast.LowSpeedDrag), coast.StockOrdinarySpeed);
        var samples = new List<AnalyticManeuverSegment>();
        SimulationTime at = coast.StartsAt;
        ShipKinematicState state = coast.Start;
        PreciseManeuverRemainder remainder = coast.Remainder;
        for (int index = 0; index < MaximumSamples && state.Velocity != ShipVelocity.Zero; index++)
        {
            AnalyticManeuverSegment sample = ThrustAndDragMotion.PlanThrustInterval(at, SampleDuration, state,
                remainder, profile, ShipAcceleration.Zero, ShipAngularRate.Zero);
            samples.Add(sample);
            at = sample.EndsAt;
            (state, remainder) = sample.EvaluatePrecise(at);
        }

        return new RadialCoastWindow(samples.ToArray(), state, remainder);
    }

    /// <summary>Evaluates position and velocity within the retained forecast without replaying its samples.</summary>
    internal ShipKinematicState StateAt(SimulationTime time) => SampleAt(time).StateAt(time);

    /// <summary>Supplies the authoritative segment to a controller taking over during the coast.</summary>
    internal AnalyticManeuverSegment SampleAt(SimulationTime time)
    {
        ulong elapsed = time.Milliseconds - samples[0].StartsAt.Milliseconds;
        ulong index = elapsed / SampleDuration.Milliseconds;
        return samples[(int)Math.Min(index, (ulong)samples.Length - 1)];
    }
}
