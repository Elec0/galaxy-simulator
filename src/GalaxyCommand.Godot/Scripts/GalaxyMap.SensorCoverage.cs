using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class GalaxyMap
{
	/// <summary>Draws the current system's sensor circles behind its axes and entity cues.</summary>
	private void DrawSensorCoverage(SystemId system)
	{
		Vector2 halfSize = Size / 2;
		if (halfSize.X <= 0 || halfSize.Y <= 0) return;

		Color edge = MapInk("7eabed");
		// An opaque, subdued fill gives overlapping sources the same coverage color.
		Color interior = _mapBackground.Lerp(edge, 0.08f);
		Vector2[] bounds = [Vector2.Zero, new(Size.X, 0), Size, new(0, Size.Y)];
		var visibleEdges = new List<Vector2[]>();
		foreach (SensorCoverageCircle circle in _snapshot!.SensorCoverage)
		{
			if (circle.Center.SystemId != system) continue;
			Vector2 position = ToVector(circle.Center.Position);
			double x = ((double)position.X - _systemCamera.X) * _systemZoom;
			double y = ((double)position.Y - _systemCamera.Y) * _systemZoom;
			double radius = (double)circle.RadiusUnits * _systemZoom;
			double nearX = Math.Max(0, Math.Abs(x) - halfSize.X);
			double nearY = Math.Max(0, Math.Abs(y) - halfSize.Y);
			if (nearX * nearX + nearY * nearY >= radius * radius) continue;

			double farX = Math.Abs(x) + halfSize.X;
			double farY = Math.Abs(y) + halfSize.Y;
			if (farX * farX + farY * farY <= radius * radius)
			{
				DrawRect(new Rect2(Vector2.Zero, Size), interior);
				continue;
			}

			Vector2[] arc = CaptureCoverageArc(x, y, radius, halfSize);
			if (Math.Abs(x) + radius <= halfSize.X && Math.Abs(y) + radius <= halfSize.Y)
			{
				DrawColoredPolygon(arc[..^1], interior);
				visibleEdges.Add(arc);
				continue;
			}

			visibleEdges.AddRange(Geometry2D.IntersectPolylineWithPolygon(arc, bounds));
			var fill = new List<Vector2>(arc);
			foreach (Vector2 corner in bounds)
			{
				double cornerX = corner.X - halfSize.X - x;
				double cornerY = corner.Y - halfSize.Y - y;
				if (cornerX * cornerX + cornerY * cornerY < radius * radius) fill.Add(corner);
			}

			// The visible arc and any covered corners bound the disk inside the canvas.
			Vector2[] hull = Geometry2D.ConvexHull([.. fill]);
			if (hull.Length <= 3) continue;
			foreach (Vector2[] polygon in Geometry2D.IntersectPolygons(hull[..^1], bounds))
				DrawColoredPolygon(polygon, interior);
		}

		foreach (Vector2[] arc in visibleEdges) DrawPolyline(arc, edge, 1.5f, true);
	}

	/// <summary>Samples the part of the perimeter that can reach the canvas with bounded screen-space work.</summary>
	private static Vector2[] CaptureCoverageArc(double x, double y, double radius, Vector2 halfSize)
	{
		double distance = Math.Sqrt(x * x + y * y);
		double viewRadius = halfSize.Length();
		double radialX = distance == 0 ? 1 : x / distance;
		double radialY = distance == 0 ? 0 : y / distance;
		double halfAngle = distance <= viewRadius ? Math.PI : Math.Asin(viewRadius / distance);
		// Keep the chord error near a quarter pixel where the segment cap allows it.
		double step = 4 * Math.Asin(Math.Sqrt(0.125 / radius));
		int segments = (int)Math.Clamp(Math.Ceiling(2 * halfAngle / step), 12, 128);
		var arc = new Vector2[segments + 1];
		for (int index = 0; index <= segments; index++)
		{
			double angle = halfAngle * (2.0 * index / segments - 1);
			double sinHalf = Math.Sin(angle / 2);
			// Resolve the visible arc relative to the canvas so far-away circles keep local precision.
			double radial = (distance - radius) + 2 * radius * sinHalf * sinHalf;
			double tangent = radius * Math.Sin(angle);
			arc[index] = halfSize + new Vector2((float)(radialX * radial + radialY * tangent),
				(float)(radialY * radial - radialX * tangent));
		}

		return arc;
	}
}
