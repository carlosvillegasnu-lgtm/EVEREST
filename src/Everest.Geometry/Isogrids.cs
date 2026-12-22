using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>Distance from a 2D point to the rib centrelines of a grid pattern, and to its nodes.</summary>
public static class GridPatterns
{
    public static readonly ParamOption[] Types =
    [
        new("isogrid", "Isogrid (triángulos)"), new("orthogrid", "Orthogrid (cuadrícula)"), new("anisogrid", "Anisogrid (rombos)"),
        new("hexagonal", "Panal hexagonal"), new("kagome", "Kagome (triángulos y hexágonos)"),
    ];

    static readonly float S3 = MathF.Sqrt(3);

    static float Family(Vector2 p, float angDeg, float spacing, float offset)
    {
        float a = angDeg * MathF.PI / 180;
        float s = -MathF.Sin(a) * p.X + MathF.Cos(a) * p.Y - offset; // distance along the normal of lines at angle a
        return MathF.Abs(s - spacing * MathF.Round(s / spacing));
    }

    /// <summary>Distance to the nearest rib centreline. L is the cell size (triangle side, square side, hexagon across flats).</summary>
    public static float Ribs(string type, Vector2 p, float L, float helixDeg)
    {
        switch (type)
        {
            case "orthogrid": return MathF.Min(Family(p, 0, L, 0), Family(p, 90, L, 0));
            case "anisogrid": return MathF.Min(Family(p, helixDeg, L, 0), Family(p, -helixDeg, L, 0));
            case "kagome":
            {
                float h = L * S3 / 2;
                return MathF.Min(Family(p, 0, h, 0), MathF.Min(Family(p, 60, h, 0), Family(p, 120, h, h / 2)));
            }
            case "hexagonal": return HexWall(p, L);
            default:
            {
                float h = L * S3 / 2;
                return MathF.Min(Family(p, 0, h, 0), MathF.Min(Family(p, 60, h, 0), Family(p, 120, h, 0)));
            }
        }
    }

    /// <summary>Distance to the nearest node where ribs meet (isogrid and orthogrid), or +∞.</summary>
    public static float Nodes(string type, Vector2 p, float L)
    {
        if (type == "orthogrid")
            return Vector2.Distance(p, new Vector2(L * MathF.Round(p.X / L), L * MathF.Round(p.Y / L)));
        if (type != "isogrid") return float.MaxValue;
        // triangular lattice a1 = (L, 0), a2 = (L/2, L√3/2)
        float h = L * S3 / 2;
        float j = p.Y / h, i = p.X / L - j / 2;
        float best = float.MaxValue;
        for (int di = 0; di <= 1; di++) for (int dj = 0; dj <= 1; dj++)
        {
            float ii = MathF.Floor(i) + di, jj = MathF.Floor(j) + dj;
            var c = new Vector2(ii * L + jj * L / 2, jj * h);
            best = MathF.Min(best, Vector2.Distance(p, c));
        }
        return best;
    }

    /// <summary>Honeycomb walls: the bisector between the two nearest cell centres (triangular lattice of pitch L).</summary>
    static float HexWall(Vector2 p, float L)
    {
        float h = L * S3 / 2;
        float j = p.Y / h, i = p.X / L - j / 2;
        Vector2 c1 = default, c2 = default; float d1 = float.MaxValue, d2 = float.MaxValue;
        for (int di = -1; di <= 2; di++) for (int dj = -1; dj <= 2; dj++)
        {
            float ii = MathF.Floor(i) + di, jj = MathF.Floor(j) + dj;
            var c = new Vector2(ii * L + jj * L / 2, jj * h);
            float d = Vector2.DistanceSquared(p, c);
            if (d < d1) { d2 = d1; c2 = c1; d1 = d; c1 = c; }
            else if (d < d2) { d2 = d; c2 = c; }
        }
        return (d2 - d1) / (2 * Vector2.Distance(c1, c2));
    }

    /// <summary>How far one repetition of the pattern runs along u, so a cylinder can close on itself.</summary>
    public static float PeriodU(string type, float L, float helixDeg) => type switch
    {
        "anisogrid" => L / MathF.Max(MathF.Sin(helixDeg * MathF.PI / 180), 0.05f),
        "kagome" => 2 * L,
        _ => L,
    };
}

/// <summary>
/// A value that fades from a start to an end value along u, along v, with depth, or radially from a point.
/// Cell size can only fade along u or v: the coordinate is warped so ribs stay continuous.
/// </summary>
public sealed class Fade
{
    public static readonly ParamOption[] Directions =
    [
        new("ninguno", "Sin fade"), new("u", "A lo largo de u"), new("v", "A lo largo de v"), new("radial", "Radial desde el centro"), new("profundidad", "Con la profundidad"),
        new("campo", "Según un campo de resultados"),
    ];
    public readonly string Dir;
    readonly float _a, _b;
    public Fade(string dir, float a, float b) { Dir = dir; _a = a; _b = b; }

    /// <param name="field">Value of the connected results field at the point (fade "campo": a and b are field values).</param>
    public float S(float u, float v, float radial, float depth, float field = 0)
    {
        float x = Dir switch { "u" => u, "v" => v, "radial" => radial, "profundidad" => depth, "campo" => field, _ => _a };
        if (Dir == "ninguno" || Math.Abs(_b - _a) < 1e-6) return 0;
        return Math.Clamp((x - _a) / (_b - _a), 0, 1);
    }

    /// <summary>Coordinate warped so that a pattern of base cell L0 shows cells growing linearly to L1 between a and b.</summary>
    public float Warp(float x, float L0, float L1)
    {
        if (Math.Abs(L1 - L0) < 1e-6 || Math.Abs(_b - _a) < 1e-6) return x;
        float a = Math.Min(_a, _b), b = Math.Max(_a, _b);
        float la = _a <= _b ? L0 : L1, lb = _a <= _b ? L1 : L0; // cell size at a and at b
        float k = (lb - la) / (b - a);
        float Inside(float t) => Math.Abs(k) < 1e-9 ? (t - a) * L0 / la : L0 / k * MathF.Log((la + k * (t - a)) / la);
        if (x <= a) return a + (x - a) * L0 / la;
        if (x >= b) return a + Inside(b) + (x - b) * L0 / lb;
        return a + Inside(x);
    }

    public float CellAt(float x, float L0, float L1)
    {
        float a = Math.Min(_a, _b), b = Math.Max(_a, _b);
        float la = _a <= _b ? L0 : L1, lb = _a <= _b ? L1 : L0;
        if (b - a < 1e-6) return L0;
        return la + (lb - la) * Math.Clamp((x - a) / (b - a), 0, 1);
    }
}

public sealed class IsogridNode : SolidNode
{
	public static readonly ParamOption[] Modes = new ParamOption[2]
	{
		new ParamOption("rebajar", "Rebajar cajeras (deja nervios)"),
		new ParamOption("anadir", "Añadir nervios hacia fuera")
	};

	public static readonly ParamOption[] Mappings = new ParamOption[2]
	{
		new ParamOption("plana", "Proyección plana"),
		new ParamOption("cilindrica", "Desarrollo cilíndrico")
	};

	public static readonly ParamOption[] Axes = new ParamOption[4]
	{
		new ParamOption("auto", "Normal media de la selección"),
		new ParamOption("x", "Eje X"),
		new ParamOption("y", "Eje Y"),
		new ParamOption("z", "Eje Z")
	};

	public static readonly ParamDef FieldName = new ParamDef("field_name", "Campo que gobierna el fade", ParamKind.Text, 0.0, null, null, "Con fade «Según un campo»: nombre del campo (von_mises, desplazamiento…). «Fade desde/hasta» son valores de ese campo", "von_mises");


    public override string Id => "lat.isogrid";

    public override string Label => "Isogrid en superficie";

    public override string Category => "Isogrids y conformes";

    public override string Description => "Nervios sobre las caras elegidas: rebaja cajeras dejando los nervios o añade nervios hacia fuera. Patrón, celda y ancho configurables, con fades a lo largo de la superficie.";


    public override IReadOnlyList<ParamDef> Params =>
    [
        new("pattern", "Patrón", ParamKind.Text, 0, DefaultText: "isogrid", Options: GridPatterns.Types),
        new("mode", "Operación", ParamKind.Text, 0, DefaultText: "rebajar", Options: Modes),
        new("cell", "Tamaño de celda", ParamKind.Length, 20, 1),
        new("w", "Ancho de nervio", ParamKind.Length, 1.5, 0.1),
        new("h", "Altura de nervio / profundidad de cajera", ParamKind.Length, 3, 0.1),
        new("node_r", "Radio de nudo", ParamKind.Length, 0, 0, Help: "Refuerzo circular donde se cruzan los nervios (isogrid y orthogrid). 0 = sin nudos"),
        new("frame", "Marco en el borde", ParamKind.Length, 2, 0, Help: "Ancho del nervio perimetral junto al borde de la selección. 0 = sin marco"),
        new("helix", "Ángulo anisogrid", ParamKind.Angle, 30, 5, 85),
        new("rot", "Giro del patrón", ParamKind.Angle, 0, -180, 180),
        new("mapping", "Cómo se desarrolla", ParamKind.Text, 0, DefaultText: "plana", Options: Mappings),
        new("axis", "Eje", ParamKind.Text, 0, DefaultText: "auto", Options: Axes),
        new("cx", "Centro X", ParamKind.Length, 0), new("cy", "Centro Y", ParamKind.Length, 0), new("cz", "Centro Z", ParamKind.Length, 0),
        new("fade", "Fade", ParamKind.Text, 0, DefaultText: "ninguno", Options: Fade.Directions),
        new("fade_a", "Fade desde", ParamKind.Length, 0), new("fade_b", "Fade hasta", ParamKind.Length, 100),
        new("w1", "Ancho al final del fade", ParamKind.Length, 1.5, 0.1),
        new("cell1", "Celda al final del fade", ParamKind.Length, 20, 1, Help: "Solo con fade a lo largo de u o de v"),
        FieldName,
    ];

    public override IReadOnlyList<PortDef> Inputs =>
        [new("in", "Sólido", SolidType), new("surf", "Superficie", SurfaceTools.SurfaceType), new("field", "Campo de resultados", PortTypes.Field, Optional: true)];

    /// <summary>The results field when the fade follows one; checked so a wrong name fails clearly.</summary>
    public static SimField? FieldFor(Fade fade, NodeInputs i)
    {
        if (fade.Dir != "campo") return null;
        var f = i.Opt<SimField>("field") ?? throw new ArgumentException("El fade «Según un campo» necesita conectar unos resultados (simulación o importados)");
        f.Require(i.T("field_name"));
        return f;
    }

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		TriSurface s = SurfaceTools.RequireSelection(i.Port<TriSurface>("surf"));
		string pattern = i.T("pattern");
		float num = (float)i.P("cell");
		float L1 = (float)i.P("cell1");
		float w0 = (float)i.P("w");
		float w1 = (float)i.P("w1");
		float h = (float)i.P("h");
		float nodeR = (float)i.P("node_r");
		float frame = (float)i.P("frame");
		float helix = (float)i.P("helix");
		float vox = SolidNode.Voxel(ctx);
		Vector3 center = new Vector3((float)i.P("cx"), (float)i.P("cy"), (float)i.P("cz"));
		SurfaceMapping map = SurfaceMapping.Create(s, i.T("mapping"), i.T("axis"), center, i.P("rot"), 0f, 0f);
		Fade fade = new Fade(i.T("fade"), (float)i.P("fade_a"), (float)i.P("fade_b"));
		SimField field = FieldFor(fade, i);
		string fname = i.T("field_name");
		string dir = fade.Dir;
		bool flag = ((dir == "u" || dir == "v") ? true : false);
		bool cellFade = flag && (double)Math.Abs(L1 - num) > 1E-06;
		float scale = 1f;
		if (map.Cylindrical && Math.Abs(i.P("rot")) < 1E-09 && (!cellFade || !(fade.Dir == "u")))
		{
			float num2 = GridPatterns.PeriodU(pattern, num, helix);
			int num3 = Math.Max(1, (int)MathF.Round(map.Circumference / num2));
			scale = map.Circumference / ((float)num3 * num2);
		}
		float cell = num * scale;
		float reach = h + 3f * vox;
		bool outward = i.T("mode") == "anadir";
		var (vector, vector2) = SurfaceTools.SelectedBounds(s);
		using (Voxels o = ParallelImplicit.Render(solid.Voxels.lib, Field, vector - new Vector3(reach), vector2 + new Vector3(reach)))
		{
			NodeOutputs nodeOutputs = SolidNode.Result(outward ? solid.Voxels.PkUnion(o) : solid.Voxels.PkSubtract(o));
			nodeOutputs.Metrics["cell_eff_mm"] = Math.Round(cell, 3);
			nodeOutputs.Metrics["mass_saving_mm3"] = Math.Round(solid.VolumeMm3 - ((Solid)nodeOutputs.Values["out"]).VolumeMm3, 1);
			return nodeOutputs;
		}
		float Field(Vector3 p)
		{
			if (!s.Project(p, reach, 0.75f * vox, out var tri, out var foot, out var depth))
			{
				return reach;
			}
			float num4 = RibSdf(foot, p);
			if (frame > 0f && s.Nearest(foot, frame, TriSurface.Set.Unselected, out tri, out var _, out var dist))
			{
				num4 = MathF.Min(num4, dist - frame);
			}
			if (!outward)
			{
				return MathF.Max(MathF.Max(0f - depth, depth - h), 0f - num4);
			}
			return MathF.Max(MathF.Max(depth, 0f - depth - h), num4);
		}
		float RibSdf(Vector3 foot, Vector3 p)
		{
			Vector2 vector3 = map.Map(foot);
			Vector2 vector4 = map.Raw(foot);
			float radial = Vector3.Distance(foot, center);
			float num4 = fade.S(vector4.X, vector4.Y, radial, 0f, field?.Sample(fname, foot) ?? 0f);
			float num5 = w0 + (w1 - w0) * num4;
			Vector2 p2 = vector3;
			float num6 = 1f;
			if (cellFade)
			{
				if (fade.Dir == "u")
				{
					p2.X = fade.Warp(vector3.X, cell, L1 * scale);
					num6 = fade.CellAt(vector3.X, cell, L1 * scale) / cell;
				}
				else
				{
					p2.Y = fade.Warp(vector3.Y, cell, L1 * scale);
					num6 = fade.CellAt(vector3.Y, cell, L1 * scale) / cell;
				}
			}
			float num7 = GridPatterns.Ribs(pattern, p2, cell, helix) * num6 - num5 / 2f;
			if (nodeR > 0f)
			{
				num7 = MathF.Min(num7, GridPatterns.Nodes(pattern, p2, cell) * num6 - nodeR);
			}
			return num7;
		}
	}
}


public sealed class ConformalLatticeNode : SolidNode
{
	private static readonly ParamOption[] Cores = new ParamOption[2]
	{
		new ParamOption("macizo", "Núcleo macizo"),
		new ParamOption("hueco", "Núcleo hueco con piel interior")
	};

    public override string Id => "lat.conformal";

    public override string Label => "Lattice conforme";

    public override string Category => "Isogrids y conformes";

    public override string Description => "Sustituye una capa bajo las caras elegidas por un TPMS que sigue la superficie (u, v y profundidad): sándwich con piel exterior, y núcleo macizo o hueco.";


    public override IReadOnlyList<ParamDef> Params =>
    [
        new("type", "Tipo", ParamKind.Text, 0, DefaultText: "gyroid", Options: TpmsNode.Types),
        new("depth", "Espesor de la capa", ParamKind.Length, 6, 0.5),
        new("skin", "Piel exterior", ParamKind.Length, 0.8, 0),
        new("core", "Debajo de la capa", ParamKind.Text, 0, DefaultText: "macizo", Options: Cores),
        new("cell", "Celda en la superficie", ParamKind.Length, 6, 0.5),
        new("cell_w", "Celda en profundidad", ParamKind.Length, 6, 0.5),
        new("t", "Espesor de lámina", ParamKind.Length, 0.6, 0.05),
        new("t1", "Espesor al final del fade", ParamKind.Length, 0.6, 0.05),
        new("fade", "Fade", ParamKind.Text, 0, DefaultText: "ninguno", Options: Fade.Directions),
        new("fade_a", "Fade desde", ParamKind.Length, 0), new("fade_b", "Fade hasta", ParamKind.Length, 100),
        new("mapping", "Cómo se desarrolla", ParamKind.Text, 0, DefaultText: "plana", Options: IsogridNode.Mappings),
        new("axis", "Eje", ParamKind.Text, 0, DefaultText: "auto", Options: IsogridNode.Axes),
        new("cx", "Centro X", ParamKind.Length, 0), new("cy", "Centro Y", ParamKind.Length, 0), new("cz", "Centro Z", ParamKind.Length, 0),
        IsogridNode.FieldName,
    ];

    public override IReadOnlyList<PortDef> Inputs =>
        [new("in", "Sólido", SolidType), new("surf", "Superficie", SurfaceTools.SurfaceType), new("field", "Campo de resultados", PortTypes.Field, Optional: true)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		TriSurface s = SurfaceTools.RequireSelection(i.Port<TriSurface>("surf"));
		float D = (float)i.P("depth");
		float skin = (float)i.P("skin");
		float num = (float)i.P("cell");
		float Lw = (float)i.P("cell_w");
		float t0 = (float)i.P("t");
		float t1 = (float)i.P("t1");
		float vox = SolidNode.Voxel(ctx);
		bool hollow = i.T("core") == "hueco";
		if (skin >= D)
		{
			throw new ArgumentException("La piel tiene que ser más fina que la capa");
		}
		Vector3 center = new Vector3((float)i.P("cx"), (float)i.P("cy"), (float)i.P("cz"));
		SurfaceMapping map = SurfaceMapping.Create(s, i.T("mapping"), i.T("axis"), center, 0.0, 0f, 0f);
		Fade fade = new Fade(i.T("fade"), (float)i.P("fade_a"), (float)i.P("fade_b"));
		SimField field = IsogridNode.FieldFor(fade, i);
		string fname = i.T("field_name");
		float cu = num;
		if (map.Cylindrical)
		{
			int num2 = Math.Max(1, (int)MathF.Round(map.Circumference / num));
			cu = map.Circumference / (float)num2;
		}
		float k = (float)Math.PI * 2f;
		string type = i.T("type");
		float reach = D + 3f * vox;
		Voxels voxels = solid.Voxels;
		var (vector, vector2) = SurfaceTools.SelectedBounds(s);
		using (Voxels o = ParallelImplicit.Render(voxels.lib, Voids, vector - new Vector3(reach), vector2 + new Vector3(reach)))
		{
			Voxels v = voxels.PkSubtract(o);
			if (hollow)
			{
				using Voxels o2 = voxels.PkOffset(0f - D);
				v.PkSubtractInPlace(o2);
			}
			NodeOutputs nodeOutputs = SolidNode.Result(v);
			nodeOutputs.Metrics["cell_eff_mm"] = Math.Round(cu, 3);
			nodeOutputs.Metrics["mass_saving_mm3"] = Math.Round(solid.VolumeMm3 - ((Solid)nodeOutputs.Values["out"]).VolumeMm3, 1);
			return nodeOutputs;
		}
		float Voids(Vector3 p)
		{
			if (!s.Project(p, reach, 0.75f * vox, out var _, out var foot, out var depth))
			{
				return reach;
			}
			float num3 = MathF.Max(skin - depth, depth - (hollow ? (D - skin) : D));
			if (num3 > vox)
			{
				return num3;
			}
			Vector2 vector3 = map.Map(foot);
			Vector2 vector4 = map.Raw(foot);
			float num4 = t0 + (t1 - t0) * fade.S(vector4.X, vector4.Y, Vector3.Distance(foot, center), depth, field?.Sample(fname, foot) ?? 0f);
			float num5 = TpmsField(type, k * vector3.X / cu, k * vector3.Y / cu, k * depth / Lw, MathF.Min(cu, Lw)) - num4 / 2f;
			return MathF.Max(num3, 0f - num5);
		}
	}


    /// <summary>|f| / |∇f| for the TPMS families, in mm for a cell of size L (k = 2π/L).</summary>
    static float TpmsField(string type, float x, float y, float z, float L)
    {
        float sx = MathF.Sin(x), cx = MathF.Cos(x), sy = MathF.Sin(y), cy = MathF.Cos(y), sz = MathF.Sin(z), cz = MathF.Cos(z);
        float f, gx, gy, gz;
        switch (type)
        {
            case "schwarz_p": f = cx + cy + cz; gx = -sx; gy = -sy; gz = -sz; break;
            case "diamond":
                f = sx * sy * sz + sx * cy * cz + cx * sy * cz + cx * cy * sz;
                gx = cx * sy * sz + cx * cy * cz - sx * sy * cz - sx * cy * sz;
                gy = sx * cy * sz - sx * sy * cz + cx * cy * cz - cx * sy * sz;
                gz = sx * sy * cz - sx * cy * sz - cx * sy * sz + cx * cy * cz; break;
            case "neovius":
                f = 3 * (cx + cy + cz) + 4 * cx * cy * cz;
                gx = -3 * sx - 4 * sx * cy * cz; gy = -3 * sy - 4 * cx * sy * cz; gz = -3 * sz - 4 * cx * cy * sz; break;
            default:
                f = sx * cy + sy * cz + sz * cx; gx = cx * cy - sz * sx; gy = -sx * sy + cy * cz; gz = -sy * sz + cz * cx; break;
        }
        float k = 2 * MathF.PI / L;
        float g = MathF.Max(k * MathF.Sqrt(gx * gx + gy * gy + gz * gz), 1e-3f * k);
        return MathF.Abs(f) / g;
    }
}

