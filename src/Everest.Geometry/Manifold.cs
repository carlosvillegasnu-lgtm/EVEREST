using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;

namespace Everest.Geometry;

/// <summary>
/// Cross-sections that print without support in LPBF when the channel runs horizontally: the teardrop and the
/// diamond have their roof at the self-supporting angle, with the tip pointing up the build direction (+Z).
/// </summary>
public static class ChannelSection
{
    public static readonly ParamOption[] Types =
    [
        new("gota", "Gota (autoportante)"), new("diamante", "Diamante (autoportante)"), new("redonda", "Redonda"),
    ];

    /// <summary>2D signed distance in the section plane: x across, y up (towards +Z), radius r, roof angle a from the plate.</summary>
    public static float Sdf(string type, float x, float y, float r, float angleRad)
    {
        float circle = MathF.Sqrt(x * x + y * y) - r;
        if (type == "redonda") return circle;
        float sa = MathF.Sin(angleRad), ca = MathF.Cos(angleRad);
        if (type == "diamante")
        {
            // rhombus tangent to the circle: walls at the roof angle, top and bottom vertices
            float ax = MathF.Abs(x), ay = MathF.Abs(y);
            return ax * sa + ay * ca - r;
        }
        // teardrop: circle plus the triangle between its two tangent points and the apex above
        float ya = r / ca;
        var apex = new Vector2(0, ya);
        var tr = new Vector2(r * sa, r * ca);
        var tl = new Vector2(-r * sa, r * ca);
        float tri = Triangle(new Vector2(x, y), apex, tr, tl);
        return MathF.Min(circle, tri);
    }

    static float Triangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        static float Seg(Vector2 p, Vector2 a, Vector2 b)
        {
            var pa = p - a; var ba = b - a;
            float h = Math.Clamp(Vector2.Dot(pa, ba) / Vector2.Dot(ba, ba), 0, 1);
            return (pa - ba * h).Length();
        }
        static float Cross(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;
        float d = MathF.Min(Seg(p, a, b), MathF.Min(Seg(p, b, c), Seg(p, c, a)));
        float s1 = Cross(b - a, p - a), s2 = Cross(c - b, p - b), s3 = Cross(a - c, p - c);
        bool inside = (s1 >= 0 && s2 >= 0 && s3 >= 0) || (s1 <= 0 && s2 <= 0 && s3 <= 0);
        return inside ? -d : d;
    }
}

/// <summary>A set of polylines swept with a channel section, as an implicit; segments are bucketed in a grid.</summary>
internal sealed class SweptChannels : IImplicit
{
	private readonly List<(Vector3 a, Vector3 b)> _seg;

	private readonly List<float> _rs;

	private readonly Dictionary<(int, int, int), List<int>> _cells = new Dictionary<(int, int, int), List<int>>();

	private readonly float _h;

	private readonly float _r;

	private readonly float _angle;

	private readonly string _type;

	public SweptChannels(IReadOnlyList<IReadOnlyList<Vector3>> paths, string type, float r, float angleRad, float reach, IReadOnlyList<IReadOnlyList<float>>? radii = null)
	{
		_type = type;
		_r = r;
		_angle = angleRad;
		_seg = new List<(Vector3, Vector3)>();
		_rs = new List<float>();
		for (int i = 0; i < paths.Count; i++)
		{
			for (int j = 0; j + 1 < paths[i].Count; j++)
			{
				if (paths[i][j] != paths[i][j + 1])
				{
					_seg.Add((paths[i][j], paths[i][j + 1]));
					_rs.Add((radii != null && j < radii[i].Count) ? radii[i][j] : r);
				}
			}
		}
		_h = Math.Max(reach / 1.5f, 0.5f);
		for (int k = 0; k < _seg.Count; k++)
		{
			Vector3 p = Vector3.Min(_seg[k].a, _seg[k].b) - new Vector3(reach);
			Vector3 p2 = Vector3.Max(_seg[k].a, _seg[k].b) + new Vector3(reach);
			(int, int, int) tuple = Cell(p);
			(int, int, int) tuple2 = Cell(p2);
			var (l, _, _) = tuple;
			for (; l <= tuple2.Item1; l++)
			{
				for (int m = tuple.Item2; m <= tuple2.Item2; m++)
				{
					for (int n = tuple.Item3; n <= tuple2.Item3; n++)
					{
						if (!_cells.TryGetValue((l, m, n), out List<int> value))
						{
							value = (_cells[(l, m, n)] = new List<int>());
						}
						value.Add(k);
					}
				}
			}
		}
	}


    (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / _h), (int)MathF.Floor(p.Y / _h), (int)MathF.Floor(p.Z / _h));

	public static Voxels Render(Library lib, IReadOnlyList<IReadOnlyList<Vector3>> paths, string type, float r, float angleRad, IReadOnlyList<IReadOnlyList<float>>? radii = null)
	{
		using (Trace.Lib("EVEREST", "manifold: barrido de canales"))
		{
			float fVoxelSize = lib.fVoxelSize;
			float num = ((radii == null) ? r : Math.Max(r, radii.SelectMany((IReadOnlyList<float> x) => x).DefaultIfEmpty(r).Max()));
			float num2 = ((type == "redonda") ? num : (num / MathF.Cos(angleRad))) + 3f * fVoxelSize;
			using Lattice lattice = new Lattice(lib);
			foreach (IReadOnlyList<Vector3> path in paths)
			{
				for (int num3 = 0; num3 + 1 < path.Count; num3++)
				{
					if (path[num3] != path[num3 + 1])
					{
						lattice.AddBeam(path[num3], path[num3 + 1], num2, num2);
					}
				}
			}
			using Voxels v = new Voxels(lib);
			v.PkRenderLattice(lattice);
			SweptChannels field = new SweptChannels(paths, type, r, angleRad, num2, radii);
			return ParallelImplicit.Intersect(v, (Vector3 p) => field.fSignedDistance(in p));
		}
	}

	public float fSignedDistance(in Vector3 p)
	{
		if (!_cells.TryGetValue(Cell(p), out List<int> value))
		{
			return _h;
		}
		float num = _h;
		foreach (int item3 in value)
		{
			(Vector3 a, Vector3 b) tuple = _seg[item3];
			Vector3 item = tuple.a;
			Vector3 item2 = tuple.b;
			float num2 = _rs[item3];
			Vector3 vector = item2 - item;
			float num3 = vector.LengthSquared();
			float num4 = Math.Clamp(Vector3.Dot(p - item, vector) / num3, 0f, 1f);
			Vector3 vector2 = item + vector * num4;
			Vector3 vector3 = vector / MathF.Sqrt(num3);
			Vector3 vector4 = p - vector2;
			Vector3 value2 = Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, vector3) * vector3;
			float y;
			if (num4 <= 0f || num4 >= 1f || value2.LengthSquared() < 0.02f)
			{
				y = vector4.Length() - num2;
			}
			else
			{
				value2 = Vector3.Normalize(value2);
				Vector3 vector5 = Vector3.Cross(vector3, value2);
				y = ChannelSection.Sdf(_type, Vector3.Dot(vector4, vector5), Vector3.Dot(vector4, value2), num2, _angle);
			}
			num = MathF.Min(num, y);
		}
		return num;
	}

	float IImplicit.fSignedDistance(in Vector3 vec)
	{
		return fSignedDistance(in vec);
	}
}


public sealed class ManifoldNode : NodeType
{


    /// <summary>
    /// A* on a voxel grid of free cells (inside the design space shrunk by the channel's outer radius, outside the keep-outs
    /// grown by it). Branches reuse earlier routes at a discount, which forms a trunk. Round channels pay a penalty when they
    /// run flatter than the self-supporting angle; teardrop and diamond sections do not need to.
    /// </summary>
    sealed class Router
    {
        readonly Vector3 _in; readonly List<Vector3> _outs;
        readonly float _cell, _flatPenaltySin, _share;
        readonly Vector3 _o; readonly int _nx, _ny, _nz;
        readonly bool[] _free;
        readonly float[] _reuse;

        public Router(Vector3 inlet, List<Vector3> outlets, Solid? space, Solid? keep, float outerR, float keepR, float cell, float flatAngle, float share)
        {
            _in = inlet; _outs = outlets; _cell = cell; _share = share;
            _flatPenaltySin = flatAngle > 0 ? MathF.Sin(flatAngle) : 0;
            var pts = outlets.Append(inlet).ToList();
            Vector3 lo, hi;
            if (space is not null) { lo = space.Min; hi = space.Max; }
            else { lo = pts.Aggregate(Vector3.Min) - new Vector3(4 * outerR); hi = pts.Aggregate(Vector3.Max) + new Vector3(4 * outerR); }
            lo = Vector3.Min(lo, pts.Aggregate(Vector3.Min)); hi = Vector3.Max(hi, pts.Aggregate(Vector3.Max));
            var ext = hi - lo;
            // keep the grid under ~3M cells
            float minCell = (float)Math.Cbrt(Math.Max(ext.X, cell) * Math.Max(ext.Y, cell) * Math.Max(ext.Z, cell) / 3e6);
            _cell = Math.Max(cell, minCell);
            _o = lo;
            _nx = Math.Max(1, (int)MathF.Ceiling(ext.X / _cell) + 1);
            _ny = Math.Max(1, (int)MathF.Ceiling(ext.Y / _cell) + 1);
            _nz = Math.Max(1, (int)MathF.Ceiling(ext.Z / _cell) + 1);
            _free = new bool[_nx * _ny * _nz];
            _reuse = new float[_free.Length];
            // Free cell: inside the design space at least outerR from its skin, and at least keepR from any keep-out.
            // Decided by distance to their surfaces (inside/outside from the nearest triangle's normal), in parallel:
            // no offset of whole bodies, which is slow for large distances.
            var spaceSurf = space is null ? null : SurfaceTools.Of(space);
            var keepSurf = keep is null ? null : SurfaceTools.Of(keep);
            Parallel.For(0, _nz, z =>
            {
                for (int y = 0; y < _ny; y++) for (int x = 0; x < _nx; x++)
                {
                    var p = Pos(x, y, z);
                    bool ok = true;
                    if (spaceSurf is not null)
                    {
                        spaceSurf.Nearest(p, float.MaxValue, TriSurface.Set.All, out var t, out var q, out var d);
                        ok = Vector3.Dot(p - q, spaceSurf.N[t]) < 0 && d >= outerR;
                    }
                    if (ok && keepSurf is not null)
                    {
                        keepSurf.Nearest(p, float.MaxValue, TriSurface.Set.All, out var t, out var q, out var d);
                        ok = Vector3.Dot(p - q, keepSurf.N[t]) > 0 && d >= keepR;
                    }
                    _free[Idx(x, y, z)] = ok;
                }
            });
        }

        int Idx(int x, int y, int z) => (z * _ny + y) * _nx + x;
        Vector3 Pos(int x, int y, int z) => _o + new Vector3(x, y, z) * _cell;
        (int, int, int) Cell(Vector3 p) => (Math.Clamp((int)MathF.Round((p.X - _o.X) / _cell), 0, _nx - 1),
            Math.Clamp((int)MathF.Round((p.Y - _o.Y) / _cell), 0, _ny - 1), Math.Clamp((int)MathF.Round((p.Z - _o.Z) / _cell), 0, _nz - 1));

        /// <summary>The free cell closest to a port (ports usually sit on the boundary, where cells are not free).</summary>
        (int, int, int) Snap(Vector3 p)
        {
            var c = Cell(p);
            if (_free[Idx(c.Item1, c.Item2, c.Item3)]) return c;
            for (int r = 1; r < Math.Max(_nx, Math.Max(_ny, _nz)); r++)
            {
                (int, int, int)? best = null; float bd = float.MaxValue;
                for (int x = -r; x <= r; x++) for (int y = -r; y <= r; y++) for (int z = -r; z <= r; z++)
                {
                    if (Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) != r) continue;
                    int X = c.Item1 + x, Y = c.Item2 + y, Z = c.Item3 + z;
                    if (X < 0 || Y < 0 || Z < 0 || X >= _nx || Y >= _ny || Z >= _nz || !_free[Idx(X, Y, Z)]) continue;
                    float d = Vector3.DistanceSquared(Pos(X, Y, Z), p);
                    if (d < bd) { bd = d; best = (X, Y, Z); }
                }
                if (best is { } b) return b;
            }
            throw new InvalidOperationException("No hay espacio libre para el canal: el espacio de diseño es demasiado estrecho para el diámetro más la pared");
        }

        public List<List<Vector3>> Route()
        {
            var start = Snap(_in);
            var routes = new List<List<Vector3>>();
            // farthest outlet first: it lays the trunk the others branch from
            foreach (var outlet in _outs.OrderByDescending(o => Vector3.Distance(o, _in)))
            {
                var goal = Snap(outlet);
                var cells = AStar(start, goal) ?? throw new InvalidOperationException($"No hay camino libre hasta la salida ({outlet.X:0.#}, {outlet.Y:0.#}, {outlet.Z:0.#})");
                foreach (var c in cells) _reuse[Idx(c.Item1, c.Item2, c.Item3)] = 1;
                var pts = Simplify(cells).Select(c => Pos(c.Item1, c.Item2, c.Item3)).ToList();
                pts.Insert(0, _in);
                pts.Add(outlet);
                // a port can fall exactly on a cell centre: drop repeated points (a zero-length step has no direction)
                var clean = new List<Vector3> { pts[0] };
                foreach (var q in pts.Skip(1)) if (Vector3.Distance(q, clean[^1]) > 1e-3f) clean.Add(q);
                if (clean.Count < 2) throw new InvalidOperationException("La entrada y la salida coinciden");
                routes.Add(Smooth(clean));
            }
            return routes;
        }

        static readonly (int, int, int)[] Moves = Enumerable.Range(-1, 3).SelectMany(x => Enumerable.Range(-1, 3).SelectMany(y => Enumerable.Range(-1, 3).Select(z => (x, y, z))))
            .Where(m => m != (0, 0, 0)).ToArray();

        List<(int, int, int)>? AStar((int, int, int) s, (int, int, int) g)
        {
            var gScore = new Dictionary<int, float> { [Idx(s.Item1, s.Item2, s.Item3)] = 0 };
            var came = new Dictionary<int, int>();
            var open = new PriorityQueue<(int, int, int), float>();
            open.Enqueue(s, 0);
            var goalPos = Pos(g.Item1, g.Item2, g.Item3);
            int goalIdx = Idx(g.Item1, g.Item2, g.Item3);
            float discount = 1 - 0.7f * _share;
            int expanded = 0;
            while (open.TryDequeue(out var c, out _))
            {
                int ci = Idx(c.Item1, c.Item2, c.Item3);
                if (ci == goalIdx)
                {
                    var path = new List<(int, int, int)> { c };
                    while (came.TryGetValue(ci, out var prev)) { ci = prev; path.Add((ci % _nx, ci / _nx % _ny, ci / (_nx * _ny))); }
                    path.Reverse();
                    return path;
                }
                if (++expanded > 4_000_000) return null;
                float gc = gScore[ci];
                foreach (var (dx, dy, dz) in Moves)
                {
                    int x = c.Item1 + dx, y = c.Item2 + dy, z = c.Item3 + dz;
                    if (x < 0 || y < 0 || z < 0 || x >= _nx || y >= _ny || z >= _nz) continue;
                    int ni = Idx(x, y, z);
                    if (!_free[ni]) continue;
                    float len = MathF.Sqrt(dx * dx + dy * dy + dz * dz) * _cell;
                    float cost = len;
                    if (_flatPenaltySin > 0 && MathF.Abs(dz) * _cell / len < _flatPenaltySin) cost *= 4;
                    if (_reuse[ni] > 0) cost *= discount;
                    float ng = gc + cost;
                    if (gScore.TryGetValue(ni, out var old) && old <= ng) continue;
                    gScore[ni] = ng; came[ni] = ci;
                    open.Enqueue((x, y, z), ng + discount * Vector3.Distance(Pos(x, y, z), goalPos));
                }
            }
            return null;
        }

        /// <summary>Drops cells while the straight line between kept points stays in free space (string pulling).</summary>
        List<(int, int, int)> Simplify(List<(int, int, int)> cells)
        {
            if (cells.Count <= 2) return cells;
            var kept = new List<(int, int, int)> { cells[0] };
            int k = 0;
            while (k < cells.Count - 1)
            {
                int far = k + 1;
                for (int j = cells.Count - 1; j > k + 1; j--)
                    if (LineFree(cells[k], cells[j])) { far = j; break; }
                kept.Add(cells[far]);
                k = far;
            }
            return kept;
        }

        bool LineFree((int, int, int) a, (int, int, int) b)
        {
            var pa = Pos(a.Item1, a.Item2, a.Item3); var pb = Pos(b.Item1, b.Item2, b.Item3);
            int steps = (int)MathF.Ceiling(Vector3.Distance(pa, pb) / (_cell * 0.5f));
            for (int s = 1; s < steps; s++)
            {
                var c = Cell(Vector3.Lerp(pa, pb, s / (float)steps));
                if (!_free[Idx(c.Item1, c.Item2, c.Item3)]) return false;
            }
            return true;
        }

        /// <summary>Chaikin corner cutting: rounds the bends while keeping the ports in place.</summary>
        static List<Vector3> Smooth(List<Vector3> p)
        {
            for (int it = 0; it < 3 && p.Count > 2; it++)
            {
                var n = new List<Vector3> { p[0] };
                for (int k = 0; k + 1 < p.Count; k++)
                {
                    var a = p[k]; var b = p[k + 1];
                    if (k > 0) n.Add(Vector3.Lerp(a, b, 0.25f));
                    if (k + 1 < p.Count - 1) n.Add(Vector3.Lerp(a, b, 0.75f));
                }
                n.Add(p[^1]);
                p = n;
            }
            return p;
        }
    }

    public override string Id => "fl.manifold";

    public override string Label => "Manifold";

    public override string Category => "Fluidos";

    public override string DefaultGroup => "concepto";

    public override string Description =>
        "Enruta canales de una entrada a varias salidas dentro del espacio de diseño, evitando las zonas prohibidas. " +
        "Sección autoportante orientada con la dirección de impresión (+Z). Da el cuerpo con canales y el fluido.";

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[16]
			{
				new ParamDef("inlet", "Entrada", ParamKind.Text, 0.0, null, null, "x, y, z en mm", "0, 0, 0"),
				new ParamDef("outlets", "Salidas", ParamKind.Text, 0.0, null, null, "x, y, z; x, y, z…", "40, 20, 30; 40, -20, 30"),
				new ParamDef("d", "Diámetro de canal", ParamKind.Length, 6.0, 0.5),
				new ParamDef("wall", "Pared", ParamKind.Length, 1.5, 0.3),
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null
			};
			IReadOnlyList<ParamOption> types = ChannelSection.Types;
			array[4] = new ParamDef("section", "Sección", ParamKind.Text, 0.0, null, null, null, "gota", types);
			array[5] = new ParamDef("angle", "Ángulo autoportante", ParamKind.Angle, 45.0, 20.0, 80.0, "Ángulo mínimo respecto a la placa que se imprime sin soporte");
			array[6] = new ParamDef("clearance", "Holgura a zonas prohibidas", ParamKind.Length, 1.0, 0.0);
			array[7] = new ParamDef("share", "Compartir tronco", ParamKind.Number, 0.5, 0.0, 1.0, "0 = cada salida va por su camino; 1 = las ramas comparten el máximo recorrido");
			array[8] = new ParamDef("cell", "Resolución del rutado", ParamKind.Length, 0.0, 0.0, null, "0 = automática (la mitad del diámetro)");
			array[9] = new ParamDef("flow", "Caudal de entrada", ParamKind.Number, 0.0, 0.0, null, "l/min. Con caudal, calcula la pérdida de carga y el reparto entre salidas (modelo por tramos)");
			types = Cfd.Fluids;
			array[10] = new ParamDef("fluid", "Fluido", ParamKind.Text, 0.0, null, null, null, "agua", types);
			types = Lista.De<ParamOption>(new ParamOption[3]
			{
				new ParamOption("no", "No (todos iguales)"),
				new ParamOption("perdida", "Mínima pérdida de carga, reparto igual"),
				new ParamOption("reparto", "Reparto igual entre salidas")
			});
			array[11] = new ParamDef("optimize", "Optimizar diámetros", ParamKind.Text, 0.0, null, null, null, "no", types);
			array[12] = new ParamDef("d_min", "Diámetro mínimo", ParamKind.Length, 2.0, 0.3);
			array[13] = new ParamDef("d_max", "Diámetro máximo", ParamKind.Length, 12.0, 0.5);
			array[14] = new ParamDef("vol_max", "Volumen de fluido máximo", ParamKind.Number, 100.0, 10.0, 1000.0, "% del volumen con el diámetro común");
			array[15] = new ParamDef("split_tol", "Tolerancia de reparto", ParamKind.Number, 10.0, 0.5, 100.0, "% que puede desviarse cada salida de su parte igual (mínima pérdida de carga)");
			return Lista.De<ParamDef>(array);
		}
	}

    public override IReadOnlyList<PortDef> Inputs =>
    [
        new("space", "Espacio de diseño", SolidNode.SolidType, Optional: true),
        new("keepout", "Zonas prohibidas", SolidNode.SolidType, Optional: true),
    ];

    public override IReadOnlyList<PortDef> Outputs => [new("out", "Cuerpo con canales", SolidNode.SolidType), new("fluid", "Fluido", SolidNode.SolidType)];


    static Library Lib(EvalContext ctx) =>
        ctx.KernelAs<GeometryKernel>().LibraryFor(float.Parse(ctx.Settings["voxel_mm"], System.Globalization.CultureInfo.InvariantCulture));

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		List<Vector3> list = SurfaceTools.ParsePoints(i.T("inlet"));
		if (list.Count != 1)
		{
			throw new ArgumentException("Indica una entrada: x, y, z");
		}
		List<Vector3> list2 = SurfaceTools.ParsePoints(i.T("outlets"));
		if (list2.Count == 0)
		{
			throw new ArgumentException("Indica al menos una salida");
		}
		float num = (float)i.P("d") / 2f;
		float wall = (float)i.P("wall");
		float num2 = (float)(i.P("angle") * Math.PI / 180.0);
		string text = i.T("section");
		List<List<Vector3>> list3 = new Router(space: i.Opt<Solid>("space"), keep: i.Opt<Solid>("keepout"), cell: (i.P("cell") > 0.0) ? ((float)i.P("cell")) : Math.Max(num, 0.5f), inlet: list[0], outlets: list2, outerR: num + wall, keepR: num + wall + (float)i.P("clearance"), flatAngle: (text == "redonda") ? num2 : 0f, share: (float)i.P("share")).Route();
		List<IReadOnlyList<Vector3>> paths = ((IEnumerable<List<Vector3>>)list3).Select((Func<List<Vector3>, IReadOnlyList<Vector3>>)((List<Vector3> p) =>
		{
			List<Vector3> list5 = p.ToList();
			if (list5.Count >= 2)
			{
				list5[0] -= Vector3.Normalize(list5[1] - list5[0]) * (wall + 1f);
				List<Vector3> list6 = list5;
				int index = list6.Count - 1;
				list6[index] += Vector3.Normalize(list5[list5.Count - 1] - list5[list5.Count - 2]) * (wall + 1f);
			}
			return list5;
		})).ToList();
		List<List<float>> list4 = null;
		JsonElement? jsonElement = null;
		if (i.P("flow") > 0.0)
		{
			(double rho, double mu, double cp, double k) tuple = Cfd.Props(i.T("fluid"));
			double item = tuple.rho;
			double item2 = tuple.mu;
			Dictionary<string, object> args = new Dictionary<string, object>
			{
				["paths"] = list3.Select((List<Vector3> p) => p.Select((Vector3 vector2) => new float[3] { vector2.X, vector2.Y, vector2.Z }).ToList()).ToList(),
				["rho"] = item,
				["mu"] = item2,
				["d_mm"] = i.P("d"),
				["flow_l_min"] = i.P("flow"),
				["d_min_mm"] = i.P("d_min"),
				["d_max_mm"] = i.P("d_max"),
				["vol_max"] = i.P("vol_max") / 100.0,
				["mode"] = i.T("optimize"),
				["split_tol"] = i.P("split_tol") / 100.0
			};
			JsonElement value = Engine.Shared.Call((i.T("optimize") == "no") ? "network.analyze" : "network.optimize", args);
			jsonElement = value;
			if (i.T("optimize") != "no")
			{
				list4 = (from a in value.GetProperty("route_d_mm").EnumerateArray()
					select (from x in a.EnumerateArray()
						select (float)x.GetDouble() / 2f).ToList()).ToList();
			}
		}
		List<IReadOnlyList<float>> radii = list4?.Select((Func<List<float>, IReadOnlyList<float>>)((List<float> l) => l)).ToList();
		Library lib = Lib(ctx);
		Voxels voxels = SweptChannels.Render(lib, paths, text, num, num2, radii);
		using Voxels v = SweptChannels.Render(lib, list3, text, num + wall, num2, list4?.Select((Func<List<float>, IReadOnlyList<float>>)((List<float> l) => l.Select((float x) => x + wall).ToList())).ToList());
		Voxels voxels2 = v.PkSubtract(voxels);
		NodeOutputs nodeOutputs = new NodeOutputs();
		Solid solid = new Solid(voxels2);
		Solid solid2 = new Solid(voxels);
		if (solid.IsEmpty || solid2.IsEmpty)
		{
			throw new InvalidOperationException("El manifold ha quedado vacío");
		}
		nodeOutputs.Values["out"] = solid;
		nodeOutputs.Values["fluid"] = solid2;
		nodeOutputs.Metrics["volume_mm3"] = Math.Round(solid.VolumeMm3, 1);
		nodeOutputs.Metrics["fluid_volume_mm3"] = Math.Round(solid2.VolumeMm3, 1);
		nodeOutputs.Metrics["size_x_mm"] = Math.Round(solid.Max.X - solid.Min.X, 2);
		nodeOutputs.Metrics["size_y_mm"] = Math.Round(solid.Max.Y - solid.Min.Y, 2);
		nodeOutputs.Metrics["size_z_mm"] = Math.Round(solid.Max.Z - solid.Min.Z, 2);
		double num3 = 0.0;
		double value2 = 0.0;
		double num4 = double.MaxValue;
		float num5 = MathF.Sin((float)(i.P("angle") * Math.PI / 180.0));
		foreach (List<Vector3> item3 in list3)
		{
			double num6 = 0.0;
			double num7 = 0.0;
			for (int num8 = 0; num8 + 1 < item3.Count; num8++)
			{
				Vector3 vector = item3[num8 + 1] - item3[num8];
				float num9 = vector.Length();
				num6 += (double)num9;
				if (num9 > 0f && MathF.Abs(vector.Z) / num9 < num5)
				{
					num7 += (double)num9;
				}
			}
			if (num6 > num3)
			{
				num3 = num6;
				value2 = ((num6 > 0.0) ? (100.0 * num7 / num6) : 0.0);
			}
			for (int num10 = 1; num10 + 1 < item3.Count; num10++)
			{
				num4 = Math.Min(num4, Circumradius(item3[num10 - 1], item3[num10], item3[num10 + 1]));
			}
		}
		nodeOutputs.Metrics["longest_route_mm"] = Math.Round(num3, 1);
		nodeOutputs.Metrics["outlets"] = list2.Count;
		nodeOutputs.Metrics["below_angle_pct"] = Math.Round(value2, 1);
		if (num4 < double.MaxValue)
		{
			nodeOutputs.Metrics["min_bend_radius_mm"] = Math.Round(num4, 1);
		}
		if (jsonElement.HasValue)
		{
			JsonElement valueOrDefault = jsonElement.GetValueOrDefault();
			nodeOutputs.Metrics["pressure_drop_pa"] = Math.Round(valueOrDefault.GetProperty("pressure_drop_pa").GetDouble(), 2);
			nodeOutputs.Metrics["max_imbalance_pct"] = Math.Round(valueOrDefault.GetProperty("max_imbalance_pct").GetDouble(), 2);
			foreach (JsonElement item4 in valueOrDefault.GetProperty("outlets").EnumerateArray())
			{
				string text2 = item4.GetProperty("name").GetString();
				nodeOutputs.Metrics["flow_l_min@" + text2] = Math.Round(item4.GetProperty("flow_l_min").GetDouble(), 4);
				nodeOutputs.Metrics["share_pct@" + text2] = Math.Round(item4.GetProperty("share_pct").GetDouble(), 2);
			}
			foreach (JsonElement item5 in valueOrDefault.GetProperty("groups").EnumerateArray())
			{
				string text3 = item5.GetProperty("name").GetString();
				nodeOutputs.Metrics["d_mm@" + text3] = Math.Round(item5.GetProperty("d_mm").GetDouble(), 3);
				nodeOutputs.Metrics["reynolds@" + text3] = Math.Round(item5.GetProperty("reynolds").GetDouble(), 0);
			}
			if (valueOrDefault.TryGetProperty("initial", out var value3))
			{
				nodeOutputs.Metrics["initial_pressure_drop_pa"] = Math.Round(value3.GetProperty("pressure_drop_pa").GetDouble(), 2);
			}
		}
		return nodeOutputs;
	}


    static double Circumradius(Vector3 a, Vector3 b, Vector3 c)
    {
        double ab = (b - a).Length(), bc = (c - b).Length(), ca = (a - c).Length();
        double area2 = Vector3.Cross(b - a, c - a).Length();
        return area2 < 1e-9 ? double.MaxValue : ab * bc * ca / (2 * area2);
    }
}

