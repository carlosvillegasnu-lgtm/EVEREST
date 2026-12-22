using System.Collections.Generic;
using System.Numerics;

namespace Everest.Geometry;

public sealed class SupportRegion
{
	public int Id;

	public string Kind = "superficie";

	public string Type = "bloque";

	public double Area;

	public double ProjArea;

	public Vector3 Low;

	public Vector2 Center;

	public Vector2 Axis;

	public float Length;

	public float Width;

	public List<Vector3> Path = new List<Vector3>();

	public List<int> Tris = new List<int>();

	public int Cells;
}
