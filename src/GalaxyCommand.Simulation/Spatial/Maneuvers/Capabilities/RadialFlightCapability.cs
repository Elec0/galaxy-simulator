namespace GalaxyCommand.Simulation;

/// <summary>Applies the shared flight model's trial ratios to one resolved ship design.</summary>
internal readonly record struct RadialFlightCapability
{
    private RadialFlightCapability(ulong forward, ulong reverse, ulong lateral, ulong ordinaryEquilibrium,
        RadialDragProfile drag)
    {
        Forward = forward;
        Reverse = reverse;
        Left = lateral;
        Right = lateral;
        OrdinaryEquilibrium = ordinaryEquilibrium;
        Drag = drag;
    }

    internal ulong Forward { get; }
    internal ulong Reverse { get; }
    internal ulong Left { get; }
    internal ulong Right { get; }
    internal ulong OrdinaryEquilibrium { get; }
    internal RadialDragProfile Drag { get; }

    /// <summary>Calibrates drag from the stock setup and derives equilibrium from live forward acceleration.</summary>
    internal static RadialFlightCapability From(EffectiveShipManeuverCapability capability)
    {
        ulong forward = capability.PrimaryAcceleration.MillimetersPerSecondSquared;
        ManeuverAcceleration stockForward = capability.StockForwardAcceleration;
        ulong floor = PercentOf(stockForward.MillimetersPerSecondSquared, 2);
        var drag = new RadialDragProfile(stockForward,
            floor == 0 ? default : new ManeuverAcceleration(floor), capability.MaximumSubCruiseSpeed);
        ulong equilibrium = capability.PrimaryAcceleration == stockForward
            ? capability.MaximumSubCruiseSpeed.MillimetersPerSecond
            : drag.EquilibriumSpeed(forward);
        return new RadialFlightCapability(forward, PercentOf(forward, 20), PercentOf(forward, 15),
            equilibrium, drag);
    }

    private static ulong PercentOf(ulong value, uint percent) => (ulong)(((UInt128)value * percent + 50) / 100);
}
