using GalaxyCommand.Simulation;

namespace GalaxyCommand.Client.Tests;

public sealed class SystemMapCoordinateTransformTests
{
    [Fact]
    public void ScreenPointInvertsThePannedAndZoomedSystemView()
    {
        SpatialPosition position = SystemMapCoordinateTransform.ScreenToSystemPosition(
            screenX: 840,
            screenY: 160,
            viewportWidth: 1280,
            viewportHeight: 720,
            cameraX: 100,
            cameraY: -50,
            zoom: 2.0f);

        Assert.Equal(new SpatialCoordinate(200), position.X);
        Assert.Equal(new SpatialCoordinate(150), position.Y);
    }

    [Theory]
    [InlineData((1L << 24) + 2)]
    [InlineData(1L << 50)]
    [InlineData(-(1L << 50))]
    public void ScreenPointerPreservesOneUnitOffsetsOnBothAxes(long camera)
    {
        int direction = Math.Sign(camera);
        SpatialPosition position = SystemMapCoordinateTransform.ScreenToSystemPosition(
            screenX: 640 - direction, screenY: 360 - direction, viewportWidth: 1280, viewportHeight: 720,
            cameraX: camera, cameraY: camera, zoom: 1);

        Assert.Equal(new SpatialPosition(new(camera - direction), new(-camera + direction)), position);
    }

    [Theory]
    [InlineData(641.75f, (1L << 50) - 1)]
    [InlineData(642f, 1L << 50)]
    [InlineData(642.25f, 1L << 50)]
    public void ScreenPointerRoundsAtTheActualHalfUnitNearEnvelopeEdge(float screenX, long expectedX)
    {
        SpatialPosition position = SystemMapCoordinateTransform.ScreenToSystemPosition(
            screenX, screenY: 360, viewportWidth: 1280, viewportHeight: 720,
            cameraX: (1L << 50) - 1, cameraY: 0, zoom: 4);

        Assert.Equal(new SpatialCoordinate(expectedX), position.X);
    }

    [Theory]
    [InlineData(1L << 50)]
    [InlineData(-(1L << 50))]
    public void CameraRelativeProjectionRoundTripsNearbyPositionsAtTheEnvelope(long edge)
    {
        var position = new SpatialPosition(new(edge), new(-edge));
        decimal cameraX = edge - 0.375m;
        decimal cameraY = edge + 0.625m;

        var (x, y) = SystemMapCoordinateTransform.SystemToScreenOffset(position, cameraX, cameraY, zoom: 4);

        Assert.Equal((1.5, -2.5), (x, y));
        Assert.Equal(position, SystemMapCoordinateTransform.ScreenToSystemPosition(
            (float)(640 + x), (float)(360 + y), viewportWidth: 1280, viewportHeight: 720, cameraX, cameraY, zoom: 4));
    }
}
