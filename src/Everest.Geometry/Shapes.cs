using PicoGK;
using System;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>Exact signed distance functions for the primitives. Z is the build/axis direction.</summary>
public static class Sdf
{

    public sealed class Box(Vector3 center, Vector3 size) : IImplicit
    {
        readonly Vector3 _half = size / 2;
        public float fSignedDistance(in Vector3 p)
        {
            var q = Vector3.Abs(p - center) - _half;
            return Vector3.Max(q, Vector3.Zero).Length() + MathF.Min(MathF.Max(q.X, MathF.Max(q.Y, q.Z)), 0);
        }
    }


    /// <summary>Hollow or solid cylinder along Z, from base z to z + height. inner = 0 gives a solid cylinder.</summary>
    public sealed class Cylinder(Vector3 basePoint, float outerR, float innerR, float height) : IImplicit
    {
        public float fSignedDistance(in Vector3 p)
        {
            var d = p - basePoint;
            float r = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
            float radial = innerR > 0 ? MathF.Max(r - outerR, innerR - r) : r - outerR;
            float axial = MathF.Abs(d.Z - height / 2) - height / 2;
            var w = new Vector2(MathF.Max(radial, 0), MathF.Max(axial, 0));
            return MathF.Min(MathF.Max(radial, axial), 0) + w.Length();
        }
    }


    public sealed class Sphere(Vector3 center, float r) : IImplicit
    {
        public float fSignedDistance(in Vector3 p) => (p - center).Length() - r;
    }


    public static BBox3 Bounds(Vector3 min, Vector3 max, float margin) =>
        new(min - new Vector3(margin), max + new Vector3(margin));
}

