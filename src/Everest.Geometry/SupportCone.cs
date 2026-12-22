using System;
using System.Numerics;

namespace Everest.Geometry;

public sealed record SupportCone(int Region, Vector2 C, float Z0, float Z1, float RBottom, float RTop, float RMid = 0f)
{
	public float RadiusAt(float z)
	{
		float num = Math.Clamp((z - Z0) / Math.Max(Z1 - Z0, 0.0001f), 0f, 1f);
		if (RMid <= 0f)
		{
			return RBottom + (RTop - RBottom) * num;
		}
		if (!(num < 0.5f))
		{
			return RMid + (RTop - RMid) * (2f * num - 1f);
		}
		return RBottom + (RMid - RBottom) * 2f * num;
	}
}
