using GalaxyCommand.Simulation;

namespace GalaxyCommand.Client;

/// <summary>
/// Converts between viewport-relative offsets and system-local coordinates.
/// Decimal camera coordinates retain sub-unit offsets at the edges of the system envelope.
/// </summary>
internal static class SystemMapCoordinateTransform
{
    /// <summary>
    /// Inverts the system-view render transform before rounding to the exact
    /// spatial coordinate accepted by a movement command.
    /// </summary>
    internal static SpatialPosition ScreenToSystemPosition(
        float screenX,
        float screenY,
        float viewportWidth,
        float viewportHeight,
        decimal cameraX,
        decimal cameraY,
        double zoom)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(viewportWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(viewportHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(zoom);

        var (offsetX, offsetY) = ScreenToMapOffset(screenX, screenY, viewportWidth, viewportHeight, zoom);
        return new SpatialPosition(
            new SpatialCoordinate((long)Math.Round(cameraX + offsetX)),
            new SpatialCoordinate((long)Math.Round(-cameraY - offsetY)));
    }

    /// <summary>Computes the unrounded offset from the viewport center in camera axes, where Y points down.</summary>
    internal static (decimal X, decimal Y) ScreenToMapOffset(
        double screenX, double screenY, double viewportWidth, double viewportHeight, double zoom) =>
        ((decimal)((screenX - viewportWidth / 2) / zoom), (decimal)((screenY - viewportHeight / 2) / zoom));

    /// <summary>Subtracts the camera before converting to floating-point pixels so nearby markers stay distinct.</summary>
    internal static (double X, double Y) SystemToScreenOffset(
        SpatialPosition position, decimal cameraX, decimal cameraY, double zoom) =>
        ((double)(position.X.Units - cameraX) * zoom, (double)(-(decimal)position.Y.Units - cameraY) * zoom);
}
