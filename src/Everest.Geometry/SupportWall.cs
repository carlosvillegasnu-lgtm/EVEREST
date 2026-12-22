using System;
using System.Numerics;

namespace Everest.Geometry;

public sealed class SupportWall
{
	public int Region;

	public Vector2[] P = Array.Empty<Vector2>();

	public float[][] Z = Array.Empty<float[]>();

	public bool Straight;
}
