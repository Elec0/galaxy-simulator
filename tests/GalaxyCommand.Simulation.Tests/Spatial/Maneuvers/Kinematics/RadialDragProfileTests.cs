namespace GalaxyCommand.Simulation.Tests;

public sealed class RadialDragProfileTests
{
    [Theory]
    [InlineData(4_000, 80, 60_000, 1_060, 270_916)]
    [InlineData(12_000, 240, 110_000, 3_180, 496_680)]
    public void StockCalibrationMatchesThePrototype(long stockThrust, long floor, long stockSpeed,
        long dragAtHalfSpeed, long cruiseSpeed)
    {
        var profile = new RadialDragProfile(new((ulong)stockThrust), new((ulong)floor), new((ulong)stockSpeed));

        Assert.Equal(0UL, profile.DragRateAt(0));
        Assert.Equal((ulong)dragAtHalfSpeed, profile.DragRateAt((ulong)(stockSpeed / 2)));
        Assert.Equal((ulong)stockThrust, profile.DragRateAt((ulong)stockSpeed));
        Assert.Equal((ulong)cruiseSpeed, profile.EquilibriumSpeed((ulong)(20 * stockThrust)));
    }

    [Fact]
    public void OpposingAndLateralThrustPreserveTheSameRadialDrag()
    {
        var profile = new RadialDragProfile(new(4_000), new(80), new(60_000));
        var velocity = new ShipVelocity(30_000, 0);

        Assert.Equal(new ShipAcceleration(-1_060, 0), profile.NetAccelerationAt(velocity, ShipAcceleration.Zero));
        Assert.Equal(new ShipAcceleration(-1_060, 600), profile.NetAccelerationAt(velocity, new(0, 600)));
        Assert.Equal(new ShipAcceleration(-1_860, 0), profile.NetAccelerationAt(velocity, new(-800, 0)));
    }

    [Fact]
    public void DragCeilingIsAppliedEvenIfTheQuadraticProductExceedsFixedWidthArithmetic()
    {
        var profile = new RadialDragProfile(new(4_000), new(80), new(60_000));

        Assert.Equal(5_000UL, profile.DragRateAt(ulong.MaxValue, 5_000));
    }

    [Fact]
    public void EngineUpgradeChangesEquilibriumWithoutChangingHullDrag()
    {
        var profile = new RadialDragProfile(new(4_000), new(80), new(60_000));

        Assert.Equal(60_000UL, profile.EquilibriumSpeed(4_000));
        Assert.True(profile.EquilibriumSpeed(4_800) > 60_000);
        Assert.Equal(4_000UL, profile.DragRateAt(60_000));
    }
}
