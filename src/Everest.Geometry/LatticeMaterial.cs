using System.Numerics;

namespace Everest.Geometry;

public sealed record LatticeMaterial(string Path, Vector3 Origin, float H)
{
	public const string PortType = "material";
}
