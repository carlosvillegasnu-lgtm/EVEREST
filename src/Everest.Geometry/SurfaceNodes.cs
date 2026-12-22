using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>Shared helpers for nodes that read or write surfaces.</summary>
public static class SurfaceTools
{
	public const string SurfaceType = "surface";

	public static readonly ParamOption[] Sides = new ParamOption[3]
	{
		new ParamOption("fuera", "Hacia fuera"),
		new ParamOption("dentro", "Hacia dentro"),
		new ParamOption("ambos", "A ambos lados")
	};

	public static TriSurface Of(Solid s)
	{
		TriSurface source = s.Source;
		if (source != null)
		{
			return source;
		}
		using Mesh m = s.Voxels.PkMesh();
		var (array, b, c) = TriSurface.FromMesh(m);
		return new TriSurface(array, b, c, null, new bool[array.Length]);
	}


    /// <summary>"x,y,z; x,y,z" (also with spaces) → points.</summary>
    public static List<Vector3> ParsePoints(string text)
    {
        var list = new List<Vector3>();
        foreach (var part in text.Split([';', '\n', '|'], StringSplitOptions.RemoveEmptyEntries))
        {
            var n = part.Replace("(", "").Replace(")", "").Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (n.Length == 0) continue;
            if (n.Length != 3) throw new ArgumentException($"Punto mal escrito «{part.Trim()}»: usa x, y, z en mm separados por comas y los puntos por punto y coma");
            list.Add(new Vector3(F(n[0]), F(n[1]), F(n[2])));
        }
        return list;
    }


    static float F(string s) => float.Parse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);


    public static HashSet<int> ParseInts(string text) =>
        text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Select(x => int.Parse(x.Trim(), CultureInfo.InvariantCulture)).ToHashSet();


    public static BBox3 Box(Vector3 lo, Vector3 hi) => new(lo, hi);


    /// <summary>Bounding box of the selected triangles.</summary>
    public static (Vector3 lo, Vector3 hi) SelectedBounds(TriSurface s)
    {
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        for (int i = 0; i < s.A.Length; i++)
        {
            if (!s.Selected[i]) continue;
            lo = Vector3.Min(lo, Vector3.Min(s.A[i], Vector3.Min(s.B[i], s.C[i])));
            hi = Vector3.Max(hi, Vector3.Max(s.A[i], Vector3.Max(s.B[i], s.C[i])));
        }
        return (lo, hi);
    }


    public static TriSurface RequireSelection(TriSurface s)
    {
        if (s.SelectedCount == 0) throw new ArgumentException("La superficie no tiene nada seleccionado: elige caras en el nodo de selección");
        return s;
    }
}


/// <summary>Implicit from a function, for one-off fields.</summary>
public sealed class FuncImplicit(Func<Vector3, float> f) : IImplicit
{
    public float fSignedDistance(in Vector3 p) => f(p);
}

public sealed class SurfaceSelectNode : NodeType
{
    public override string Id => "sel.surface";
    public override string Label => "Seleccionar superficie";
    public override string Category => "Superficies";
    public override string Description => "Elige caras de la pieza para usarlas en isogrids, lattices conformes, cortes o límites. Con el nodo seleccionado, haz clic en la pieza del visor (Mayús añade). En un STEP se elige la cara exacta.";
    public static readonly ParamOption[] Modes =
    [
        new("visor", "Clic en el visor"), new("direccion", "Por orientación"), new("caras", "Por número de cara (STEP)"), new("todo", "Toda la superficie"),
    ];
    public override IReadOnlyList<ParamDef> Params =>
    [
        new("mode", "Cómo elegir", ParamKind.Text, 0, DefaultText: "visor", Options: Modes),
        new("seeds", "Puntos elegidos", ParamKind.Text, 0, Help: "x, y, z; x, y, z… Se rellena al hacer clic en el visor", DefaultText: ""),
        new("tol", "Tolerancia de borde", ParamKind.Angle, 15, 1, 89, Help: "Giro máximo entre triángulos vecinos para seguir creciendo (sin STEP)"),
        new("dx", "Dirección X", ParamKind.Number, 0), new("dy", "Dirección Y", ParamKind.Number, 0), new("dz", "Dirección Z", ParamKind.Number, 1),
        new("cone", "Cono de orientación", ParamKind.Angle, 10, 0, 180),
        new("faces", "Caras", ParamKind.Text, 0, Help: "Números de cara del STEP: 3, 7, 12", DefaultText: ""),
    ];
    public override IReadOnlyList<PortDef> Inputs => [new("in", "Sólido", SolidNode.SolidType)];
    public override IReadOnlyList<PortDef> Outputs => [new("surf", "Superficie", SurfaceTools.SurfaceType)];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var solid = i.Port<Solid>("in");
        var s = SurfaceTools.Of(solid);
        bool[] sel = i.T("mode") switch
        {
            "direccion" => s.ByDirection(new Vector3((float)i.P("dx"), (float)i.P("dy"), (float)i.P("dz")) is var d && d.Length() > 0 ? d : throw new ArgumentException("La dirección no puede ser (0, 0, 0)"), i.P("cone")),
            "caras" => s.ByFaces(SurfaceTools.ParseInts(i.T("faces"))),
            "todo" => Enumerable.Repeat(true, s.A.Length).ToArray(),
            _ => s.GrowFromSeeds(SurfaceTools.ParsePoints(i.T("seeds")), i.P("tol")),
        };
        var surf = s.WithSelection(sel);
        var o = new NodeOutputs();
        o.Values["surf"] = surf;
        o.Metrics["selected_area_mm2"] = Math.Round(surf.SelectedArea, 1);
        o.Metrics["selected_triangles"] = surf.SelectedCount;
        if (surf.Face.Any(f => f >= 0))
            o.Metrics["selected_faces"] = Enumerable.Range(0, sel.Length).Where(t => sel[t]).Select(t => surf.Face[t]).Distinct().Count();
        return o;
    }
}

public sealed class ThickenNode : SolidNode
{
    public override string Id => "sel.thicken";
    public override string Label => "Engrosar superficie";
    public override string Category => "Superficies";
    public override string Description => "Convierte las caras elegidas en un sólido de espesor dado: sirve como herramienta de corte, zona prohibida o refuerzo.";
    public override IReadOnlyList<ParamDef> Params =>
    [
        new("t", "Espesor", ParamKind.Length, 2, 0.01),
        new("side", "Lado", ParamKind.Text, 0, DefaultText: "fuera", Options: SurfaceTools.Sides),
    ];
    public override IReadOnlyList<PortDef> Inputs => [new("surf", "Superficie", SurfaceTools.SurfaceType)];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var s = SurfaceTools.RequireSelection(i.Port<TriSurface>("surf"));
        float t = (float)i.P("t"), vox = Voxel(ctx);
        var side = i.T("side");
        float reach = t + 2 * vox;
        float Imp(Vector3 p)
        {
            if (!s.Nearest(p, reach, TriSurface.Set.Selected, out var tri, out var q, out var d)) return reach;
            float o = -s.Depth(p, tri, q); // outward distance along the normal
            // points that project past the edge of the selection are outside: the slab ends flush with the selection
            float lateral = (p - q - (-o) * -s.N[tri]).Length();
            if (lateral > 0.5f * vox) return MathF.Max(lateral - 0.5f * vox, 1e-3f);
            return side switch
            {
                "ambos" => d - t / 2,
                "dentro" => Math.Max(Math.Max(-o - t, o), d - t),
                _ => Math.Max(Math.Max(o - t, -o), d - t),
            };
        }
        var (lo, hi) = SurfaceTools.SelectedBounds(s);
        return Result(ParallelImplicit.Render(Lib(ctx), Imp, lo - new Vector3(reach), hi + new Vector3(reach)));
    }
}

public sealed class CutBySurfaceNode : SolidNode
{
    public override string Id => "sel.cut";
    public override string Label => "Cortar con superficie";
    public override string Category => "Superficies";
    public override string Description => "Corta el sólido por las caras elegidas (prolongadas más allá de su borde) y conserva un lado. También sirve como límite de diseño.";
    static readonly ParamOption[] Keep = [new("dentro", "Lado interior (contra la normal)"), new("fuera", "Lado exterior (hacia la normal)")];
    public override IReadOnlyList<ParamDef> Params => [new("keep", "Conservar", ParamKind.Text, 0, DefaultText: "dentro", Options: Keep)];
    public override IReadOnlyList<PortDef> Inputs => [new("in", "Sólido", SolidType), new("surf", "Superficie", SurfaceTools.SurfaceType)];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var solid = i.Port<Solid>("in");
        var s = SurfaceTools.RequireSelection(i.Port<TriSurface>("surf"));
        float sign = i.T("keep") == "fuera" ? -1 : 1;
        return Result(ParallelImplicit.Intersect(solid.Voxels, p =>
        {
            s.Nearest(p, float.MaxValue, TriSurface.Set.Selected, out var tri, out var q, out _);
            return sign * Vector3.Dot(p - q, s.N[tri]); // above the surface is positive
        }));
    }
}
