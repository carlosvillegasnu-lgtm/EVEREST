using System;
using System.Numerics;

namespace Everest.Geometry;

public sealed record SupportBranch(int Region, Vector3 A, Vector3 B, float RA, float RB)
{
	public double Tilt => Math.Atan2(Vector2.Distance(new Vector2(A.X, A.Y), new Vector2(B.X, B.Y)), B.Z - A.Z) * 180.0 / Math.PI;

	public Vector2 At(float z)
	{
		float num = Frac(z);
		return new Vector2(A.X + num * (B.X - A.X), A.Y + num * (B.Y - A.Y));
	}

	public float RadiusAt(float z)
	{
		return RA + Frac(z) * (RB - RA);
	}

	private float Frac(float z)
	{
		return Math.Clamp((z - A.Z) / Math.Max(B.Z - A.Z, 1E-05f), 0f, 1f);
	}
}
