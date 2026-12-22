using PicoGK;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>
/// A triangulated surface with some triangles selected. It is the value that flows on "surface" ports:
/// selected faces drive isogrids, conformal lattices, cuts and design limits.
/// Holds every triangle of the part (not only the selected ones) so a point can be tested against the whole
/// surface: "is the closest surface here part of the selection?".
/// </summary>
public sealed class TriSurface
{


    /// <summary>Closest triangle among all, selected only, or unselected only.</summary>
    public enum Set { All, Selected, Unselected }


    /// <summary>
    /// Bounding volume hierarchy over triangle indices (median split on the longest axis, leaves of up to 8).
    /// Nearest-triangle queries descend the closer child first and prune boxes farther than the best hit, so far
    /// points cost about as little as near ones.
    /// </summary>
    sealed class Grid
    {
        // Pieces the tree is built on: the surface's triangles, with large ones split so no piece is much longer than
        // the typical size. STEP tessellations cover flat faces with long thin triangles spanning the whole part;
        // without splitting, every box overlaps every query and the search degrades to checking them all.
        readonly Vector3[] _a, _b, _c;
        readonly int[] _parent;
        readonly int[] _tri;
        readonly List<Node> _nodes = new();
        struct Node { public Vector3 Lo, Hi; public int Left, Right, Start, Count; }

        public Grid(TriSurface s, Func<int, bool> include)
        {
            var ids = Enumerable.Range(0, s.A.Length).Where(include).ToArray();
            var a = new List<Vector3>(); var b = new List<Vector3>(); var c = new List<Vector3>(); var parent = new List<int>();
            if (ids.Length > 0)
            {
                var ext = s.Max - s.Min;
                float limit = Math.Max(ext.Length() / 60, 1e-3f);
                void Add(Vector3 p, Vector3 q, Vector3 r, int t, int depth)
                {
                    float e = MathF.Max(Vector3.Distance(p, q), MathF.Max(Vector3.Distance(q, r), Vector3.Distance(r, p)));
                    if (e <= limit || depth >= 8) { a.Add(p); b.Add(q); c.Add(r); parent.Add(t); return; }
                    // split across the longest edge (keeps pieces compact)
                    if (Vector3.Distance(p, q) >= Vector3.Distance(q, r) && Vector3.Distance(p, q) >= Vector3.Distance(r, p)) { var m = (p + q) / 2; Add(p, m, r, t, depth + 1); Add(m, q, r, t, depth + 1); }
                    else if (Vector3.Distance(q, r) >= Vector3.Distance(r, p)) { var m = (q + r) / 2; Add(p, q, m, t, depth + 1); Add(p, m, r, t, depth + 1); }
                    else { var m = (r + p) / 2; Add(p, q, m, t, depth + 1); Add(m, q, r, t, depth + 1); }
                }
                foreach (var t in ids) Add(s.A[t], s.B[t], s.C[t], t, 0);
            }
            _a = a.ToArray(); _b = b.ToArray(); _c = c.ToArray(); _parent = parent.ToArray();
            _tri = Enumerable.Range(0, _a.Length).ToArray();
            if (_tri.Length == 0) return;
            var cen = new Vector3[_a.Length];
            for (int k = 0; k < cen.Length; k++) cen[k] = (_a[k] + _b[k] + _c[k]) / 3;
            _keys = new float[_tri.Length];
            Build(0, _tri.Length, cen);
            _keys = null;
            _arr = _nodes.ToArray();
        }

        float[]? _keys;
        Node[] _arr = [];

        int Build(int start, int count, Vector3[] cen)
        {
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            for (int k = start; k < start + count; k++)
            {
                int t = _tri[k];
                lo = Vector3.Min(lo, Vector3.Min(_a[t], Vector3.Min(_b[t], _c[t])));
                hi = Vector3.Max(hi, Vector3.Max(_a[t], Vector3.Max(_b[t], _c[t])));
            }
            int id = _nodes.Count;
            _nodes.Add(new Node { Lo = lo, Hi = hi, Left = -1, Right = -1, Start = start, Count = count });
            if (count <= 8) return id;
            var ext = hi - lo;
            int axis = ext.X >= ext.Y && ext.X >= ext.Z ? 0 : ext.Y >= ext.Z ? 1 : 2;
            var keys = _keys!;
            for (int k = start; k < start + count; k++) { var c = cen[_tri[k]]; keys[k] = axis == 0 ? c.X : axis == 1 ? c.Y : c.Z; }
            Array.Sort(keys, _tri, start, count); // sorts the triangle indices by their key, no comparer delegate
            int half = count / 2;
            int l = Build(start, half, cen);
            int r = Build(start + half, count - half, cen);
            var n = _nodes[id]; n.Left = l; n.Right = r; n.Count = 0; _nodes[id] = n;
            return id;
        }

        static float BoxDist2(Vector3 p, Vector3 lo, Vector3 hi)
        {
            var d = Vector3.Max(Vector3.Max(lo - p, p - hi), Vector3.Zero);
            return d.LengthSquared();
        }

        public bool Nearest(Vector3 p, float maxDist, out int tri, out Vector3 q, out float dist)
        {
            tri = -1; q = default; dist = float.MaxValue;
            if (_tri.Length == 0) return false;
            float best2 = maxDist == float.MaxValue ? float.MaxValue : maxDist * maxDist;
            Span<int> stack = stackalloc int[128];
            int sp = 0;
            stack[sp++] = 0;
            while (sp > 0)
            {
                ref readonly var n = ref _arr[stack[--sp]];
                if (BoxDist2(p, n.Lo, n.Hi) >= best2) continue;
                if (n.Left < 0)
                {
                    for (int k = n.Start; k < n.Start + n.Count; k++)
                    {
                        int t = _tri[k];
                        var c = ClosestOnTriangle(p, _a[t], _b[t], _c[t]);
                        float d2 = Vector3.DistanceSquared(p, c);
                        if (d2 < best2) { best2 = d2; tri = _parent[t]; q = c; }
                    }
                    continue;
                }
                ref readonly var L = ref _arr[n.Left]; ref readonly var R = ref _arr[n.Right];
                float dl = BoxDist2(p, L.Lo, L.Hi), dr = BoxDist2(p, R.Lo, R.Hi);
                // push the farther child first so the nearer one is searched first
                if (dl < dr) { stack[sp++] = n.Right; stack[sp++] = n.Left; }
                else { stack[sp++] = n.Left; stack[sp++] = n.Right; }
            }
            if (tri < 0) return false;
            dist = MathF.Sqrt(best2);
            return true;
        }
    }

	public readonly Vector3[] A;

	public readonly Vector3[] B;

	public readonly Vector3[] C;

	public readonly Vector3[] N;

	public readonly int[] Face;

	public readonly bool[] Selected;

	private readonly Lazy<Grid> _all;

	private readonly Lazy<Grid> _sel;

	private readonly Lazy<Grid> _unsel;

	public float[]? CornerNormals { get; init; }

    public int SelectedCount { get; }

    public double SelectedArea { get; }

    public Vector3 Min { get; }

    public Vector3 Max { get; }

	public TriSurface(Vector3[] a, Vector3[] b, Vector3[] c, int[]? face, bool[] selected)
	{
		TriSurface s = this;
		A = a;
		B = b;
		C = c;
		Selected = selected;
		Face = face ?? Enumerable.Repeat(-1, a.Length).ToArray();
		N = new Vector3[a.Length];
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		double num = 0.0;
		int num2 = 0;
		for (int i = 0; i < a.Length; i++)
		{
			Vector3 vector3 = Vector3.Cross(b[i] - a[i], c[i] - a[i]);
			float num3 = vector3.Length();
			N[i] = ((num3 > 0f) ? (vector3 / num3) : Vector3.UnitZ);
			if (selected[i])
			{
				num += (double)(num3 / 2f);
				num2++;
			}
			vector = Vector3.Min(vector, Vector3.Min(a[i], Vector3.Min(b[i], c[i])));
			vector2 = Vector3.Max(vector2, Vector3.Max(a[i], Vector3.Max(b[i], c[i])));
		}
		SelectedArea = num;
		SelectedCount = num2;
		Min = vector;
		Max = vector2;
		_all = new Lazy<Grid>(() => new Grid(s, (int _) => true));
		_sel = new Lazy<Grid>(() => new Grid(s, (int num4) => selected[num4]));
		_unsel = new Lazy<Grid>(() => new Grid(s, (int num4) => !selected[num4]));
	}


    public static (Vector3[] a, Vector3[] b, Vector3[] c) FromMesh(Mesh m)
    {
        int n = m.nTriangleCount();
        var a = new Vector3[n]; var b = new Vector3[n]; var c = new Vector3[n];
        for (int i = 0; i < n; i++) m.GetTriangle(i, out a[i], out b[i], out c[i]);
        return (a, b, c);
    }


    public TriSurface WithSelection(bool[] sel) => new(A, B, C, Face, sel);


    public Vector3 Centroid(int i) => (A[i] + B[i] + C[i]) / 3;


    public bool Nearest(Vector3 p, float maxDist, Set set, out int tri, out Vector3 q, out float dist)
    {
        var g = (set switch { Set.Selected => _sel, Set.Unselected => _unsel, _ => _all }).Value;
        return g.Nearest(p, maxDist, out tri, out q, out dist);
    }


    /// <summary>
    /// Projects a point onto the selected faces: succeeds when its closest selected point is straight along the normal
    /// (not past the edge of the selection), within reach. Depth is positive below the surface (inside the part).
    /// </summary>
    public bool Project(Vector3 p, float reach, float tol, out int tri, out Vector3 foot, out float depth)
    {
        depth = 0;
        if (!Nearest(p, reach, Set.Selected, out tri, out foot, out _)) return false;
        depth = Depth(p, tri, foot);
        var lateral = p - foot + depth * N[tri];
        return lateral.Length() <= tol;
    }


    /// <summary>Signed distance-like depth below the surface: positive inside (against the outward normal).</summary>
    public float Depth(Vector3 p, int tri, Vector3 q) => Vector3.Dot(q - p, N[tri]);


    public Vector3 AverageSelectedNormal()
    {
        var s = Vector3.Zero;
        for (int i = 0; i < A.Length; i++)
            if (Selected[i]) s += N[i] * (Vector3.Cross(B[i] - A[i], C[i] - A[i]).Length() / 2);
        return s.Length() > 1e-9 ? Vector3.Normalize(s) : Vector3.UnitZ;
    }


    // ---------------- selection rules ----------------

    /// <summary>Triangles that share an edge (vertices matched by position within a tolerance).</summary>
    public int[][] Neighbours()
    {
        var map = new Dictionary<(long, long, long), int>();
        int Key(Vector3 v)
        {
            var k = ((long)MathF.Round(v.X * 1e4f), (long)MathF.Round(v.Y * 1e4f), (long)MathF.Round(v.Z * 1e4f));
            if (!map.TryGetValue(k, out var id)) map[k] = id = map.Count;
            return id;
        }
        var edges = new Dictionary<(int, int), List<int>>();
        void Edge(int u, int v, int t)
        {
            var e = u < v ? (u, v) : (v, u);
            if (!edges.TryGetValue(e, out var l)) edges[e] = l = new List<int>(2);
            l.Add(t);
        }
        for (int i = 0; i < A.Length; i++)
        {
            int a = Key(A[i]), b = Key(B[i]), c = Key(C[i]);
            Edge(a, b, i); Edge(b, c, i); Edge(c, a, i);
        }
        var nb = new List<int>[A.Length];
        for (int i = 0; i < nb.Length; i++) nb[i] = new List<int>(3);
        foreach (var l in edges.Values)
            for (int x = 0; x < l.Count; x++) for (int y = 0; y < l.Count; y++) if (x != y) nb[l[x]].Add(l[y]);
        return nb.Select(l => l.ToArray()).ToArray();
    }


    /// <summary>
    /// Smooth region around each seed: grows across edges while neighbouring normals turn less than the tolerance.
    /// Stops at sharp edges, follows curved faces (a cylinder turns a fraction of a degree per triangle).
    /// When the surface has B-rep faces, a seed selects its whole face instead: exact, no tolerance needed.
    /// </summary>
    public bool[] GrowFromSeeds(IEnumerable<Vector3> seeds, double toleranceDeg)
    {
        var sel = new bool[A.Length];
        var seedTris = new List<int>();
        foreach (var s in seeds)
            if (Nearest(s, float.MaxValue, Set.All, out var t, out _, out _)) seedTris.Add(t);
        if (seedTris.Count == 0) return sel;
        if (Face.Any(f => f >= 0))
        {
            var faces = seedTris.Select(t => Face[t]).ToHashSet();
            for (int i = 0; i < sel.Length; i++) sel[i] = faces.Contains(Face[i]);
            return sel;
        }
        // Normals of the remeshed voxel surface are noisy; smooth them once over the neighbourhood first
        var nb = Neighbours();
        var smooth = new Vector3[A.Length];
        for (int i = 0; i < A.Length; i++)
        {
            var s = N[i];
            foreach (var j in nb[i]) s += N[j];
            smooth[i] = Vector3.Normalize(s);
        }
        float cosTol = (float)Math.Cos(toleranceDeg * Math.PI / 180);
        var queue = new Queue<int>();
        foreach (var t in seedTris) if (!sel[t]) { sel[t] = true; queue.Enqueue(t); }
        while (queue.Count > 0)
        {
            int t = queue.Dequeue();
            foreach (var j in nb[t])
                if (!sel[j] && Vector3.Dot(smooth[t], smooth[j]) >= cosTol) { sel[j] = true; queue.Enqueue(j); }
        }
        return sel;
    }


    public bool[] ByDirection(Vector3 dir, double coneDeg)
    {
        var d = Vector3.Normalize(dir);
        float c = (float)Math.Cos(coneDeg * Math.PI / 180);
        return N.Select(n => Vector3.Dot(n, d) >= c).ToArray();
    }


    public bool[] ByFaces(IReadOnlySet<int> faces) => Face.Select(faces.Contains).ToArray();


    // ---------------- geometry ----------------

    /// <summary>Closest point on triangle (Ericson, Real-Time Collision Detection 5.1.5).</summary>
    public static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + d1 / (d1 - d3) * ab;
        var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + d2 / (d2 - d6) * ac;
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (d4 - d3) / ((d4 - d3) + (d5 - d6)) * (c - b);
        float den = 1 / (va + vb + vc);
        return a + ab * (vb * den) + ac * (vc * den);
    }
}


/// <summary>
/// How a 3D surface point gets 2D pattern coordinates (u, v): projected on a plane, or unrolled from a cylinder
/// (u is arc length at the reference radius, so cells keep their size on the surface).
/// </summary>
public sealed class SurfaceMapping
{
    public readonly bool Cylindrical;
    readonly Vector3 _e1, _e2, _axis, _center;
    public readonly float Radius;
    readonly float _cos, _sin, _u0, _v0;

    SurfaceMapping(bool cyl, Vector3 e1, Vector3 e2, Vector3 axis, Vector3 center, float radius, double rotDeg, float u0, float v0)
    {
        Cylindrical = cyl; _e1 = e1; _e2 = e2; _axis = axis; _center = center; Radius = radius;
        _cos = (float)Math.Cos(rotDeg * Math.PI / 180); _sin = (float)Math.Sin(rotDeg * Math.PI / 180); _u0 = u0; _v0 = v0;
    }

    public static Vector3 AxisVector(string a) => a switch { "x" => Vector3.UnitX, "y" => Vector3.UnitY, _ => Vector3.UnitZ };

    /// <param name="mode">"plana" (projection along the average normal, or the given axis), or "cilindrica".</param>
    public static SurfaceMapping Create(TriSurface s, string mode, string axis, Vector3 center, double rotDeg, float u0, float v0)
    {
        if (mode == "cilindrica")
        {
            var ax = AxisVector(axis);
            // reference radius = area-weighted mean distance of the selection to the axis
            double sum = 0, w = 0;
            for (int i = 0; i < s.A.Length; i++)
            {
                if (!s.Selected[i]) continue;
                var c = s.Centroid(i) - center;
                var r = c - Vector3.Dot(c, ax) * ax;
                double a = Vector3.Cross(s.B[i] - s.A[i], s.C[i] - s.A[i]).Length() / 2;
                sum += r.Length() * a; w += a;
            }
            float radius = w > 0 ? (float)(sum / w) : 1;
            var e1 = Vector3.Normalize(Math.Abs(ax.X) < 0.9f ? Vector3.Cross(ax, Vector3.UnitX) : Vector3.Cross(ax, Vector3.UnitY));
            var e2 = Vector3.Cross(ax, e1);
            return new SurfaceMapping(true, e1, e2, ax, center, radius, rotDeg, u0, v0);
        }
        var n = axis == "auto" ? s.AverageSelectedNormal() : AxisVector(axis);
        var helper = Math.Abs(n.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitY;
        var b1 = Vector3.Normalize(Vector3.Cross(helper, n));
        var b2 = Vector3.Normalize(Vector3.Cross(n, b1));
        return new SurfaceMapping(false, b1, b2, n, Vector3.Zero, 0, rotDeg, u0, v0);
    }

    /// <summary>Pattern coordinates before rotation (u along the surface, v across), in mm.</summary>
    public Vector2 Raw(Vector3 p)
    {
        if (!Cylindrical) return new Vector2(Vector3.Dot(p, _e1), Vector3.Dot(p, _e2));
        var d = p - _center;
        float ang = MathF.Atan2(Vector3.Dot(d, _e2), Vector3.Dot(d, _e1));
        return new Vector2(Radius * ang, Vector3.Dot(d, _axis));
    }

    public Vector2 Map(Vector3 p)
    {
        var r = Raw(p);
        return new Vector2(_cos * r.X - _sin * r.Y - _u0, _sin * r.X + _cos * r.Y - _v0);
    }

    /// <summary>Circumference at the reference radius (cylindrical only), to make the pattern close on itself.</summary>
    public float Circumference => Cylindrical ? 2 * MathF.PI * Radius : 0;
}
