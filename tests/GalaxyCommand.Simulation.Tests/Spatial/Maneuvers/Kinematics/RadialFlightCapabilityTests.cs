namespace GalaxyCommand.Simulation.Tests;

public sealed class RadialFlightCapabilityTests
{
    [Fact]
    public void BundledCalibrationUsesAuthoredOrdinarySpeedAndPrototypeAxisRatios()
    {
        var authored = new ShipManeuverCapability(10_000, new(10_000), null, new(300_000), new(1_000_000),
            new(45_000), new(10_000));

        RadialFlightCapability radial = RadialFlightCapability.From(authored.ResolveForMass(authored.BaseMassKilograms));

        Assert.Equal(10_000UL, radial.Forward);
        Assert.Equal(2_000UL, radial.Reverse);
        Assert.Equal(1_500UL, radial.Left);
        Assert.Equal(1_500UL, radial.Right);
        Assert.Equal(300_000UL, radial.OrdinaryEquilibrium);
        Assert.Equal(radial.Forward, radial.Drag.DragRateAt(radial.OrdinaryEquilibrium));
        Assert.Equal(1_354_584UL, radial.Drag.EquilibriumSpeed(radial.Forward * 20));
    }

    [Theory]
    [InlineData(5_000, 20_000, 426_423)]
    [InlineData(20_000, 5_000, 209_956)]
    public void EffectiveForwardAccelerationChangesEquilibriumAgainstTheStockDragCurve(
        ulong effectiveMass, ulong effectiveForward, ulong expectedEquilibrium)
    {
        var authored = new ShipManeuverCapability(10_000, new(10_000), null, new(300_000), new(1_000_000),
            new(45_000), new(10_000));
        RadialFlightCapability stock = RadialFlightCapability.From(authored.ResolveForMass(authored.BaseMassKilograms));

        RadialFlightCapability effective = RadialFlightCapability.From(authored.ResolveForMass(effectiveMass));

        Assert.Equal(effectiveForward, effective.Forward);
        Assert.Equal(stock.Drag.LowSpeedDrag, effective.Drag.LowSpeedDrag);
        Assert.Equal(stock.Drag.DragRateAt(300_000), effective.Drag.DragRateAt(300_000));
        Assert.Equal(expectedEquilibrium, effective.OrdinaryEquilibrium);
    }
}
