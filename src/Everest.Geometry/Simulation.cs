using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Everest.Geometry;

/// <summary>
/// Results on a mesh: points, the outer surface for display, and named fields per point (scalars, or vectors such as
/// a displacement or a mode shape). Comes from Everest's own analyses or from another tool (VTU…). Can be sampled at any
/// point, which is how stress drives the density of an isogrid or a conformal lattice.
/// </summary>
public sealed class SimField
{
    public Vector3[] Points { get; }
    public int[] Tris { get; }
    public Dictionary<string, float[]> Scalars { get; } = new();
    public Dictionary<string, Vector3[]> Vectors { get; } = new();
    public string FieldPath { get; }
    public string? VtuPath { get; init; }
    readonly Lazy<PointGrid> _grid;

    public SimField(string path)
    {
        FieldPath = path;
        using var f = new BinaryReader(File.OpenRead(path));
        if (new string(f.ReadChars(4)) != "EVF1") throw new InvalidDataException("Fichero de resultados no válido");
        int np = (int)f.ReadUInt32(), nt = (int)f.ReadUInt32(), nf = (int)f.ReadUInt32();
        Points = new Vector3[np];
        for (int i = 0; i < np; i++) Points[i] = new(f.ReadSingle(), f.ReadSingle(), f.ReadSingle());
        Tris = new int[nt * 3];
        for (int i = 0; i < Tris.Length; i++) Tris[i] = (int)f.ReadUInt32();
        for (int k = 0; k < nf; k++)
        {
            var name = System.Text.Encoding.UTF8.GetString(f.ReadBytes(f.ReadUInt16()));
            int comp = f.ReadByte();
            if (comp == 1) { var a = new float[np]; for (int i = 0; i < np; i++) a[i] = f.ReadSingle(); Scalars[name] = a; }
            else
            {
                var a = new Vector3[np];
                for (int i = 0; i < np; i++) { a[i] = new(f.ReadSingle(), f.ReadSingle(), f.ReadSingle()); for (int c = 3; c < comp; c++) f.ReadSingle(); }
                Vectors[name] = a;
            }
        }
        _grid = new(() => new PointGrid(Points));
    }

    public IEnumerable<string> Names => Scalars.Keys.Concat(Vectors.Keys);

    /// <summary>All values of a field (magnitudes for vectors).</summary>
    public IEnumerable<float> Values(string name) =>
        Scalars.TryGetValue(name, out var s) ? s : Vectors.TryGetValue(name, out var v) ? v.Select(x => x.Length()) : throw new ArgumentException($"El campo «{name}» no existe");

    /// <summary>Value of a field at the point (nearest result point). Vector fields give their magnitude.</summary>
    public float Sample(string name, Vector3 p)
    {
        int i = _grid.Value.Nearest(p);
        if (Scalars.TryGetValue(name, out var s)) return s[i];
        if (Vectors.TryGetValue(name, out var v)) return v[i].Length();
        throw new ArgumentException($"El campo «{name}» no existe (hay: {string.Join(", ", Names)})");
    }

    public void Require(string name)
    {
        if (!Scalars.ContainsKey(name) && !Vectors.ContainsKey(name))
            throw new ArgumentException($"El campo «{name}» no existe (hay: {string.Join(", ", Names)})");
    }

    /// <summary>
    /// k-d tree over the points: nearest-point queries in logarithmic time wherever the query is (a hash grid
    /// degrades badly for points far from the cloud, which is what made graded lattices hang).
    /// </summary>
    sealed class PointGrid
    {
        readonly Vector3[] _p;
        readonly int[] _idx;
        readonly int[] _axis; // split axis per node (implicit tree over _idx ranges, node = middle index)
        readonly Vector3[] _lo, _hi; // bounding box of each node's range: prunes far queries properly
        public PointGrid(Vector3[] p)
        {
            _p = p;
            _idx = Enumerable.Range(0, p.Length).ToArray();
            int n = Math.Max(1, p.Length);
            _axis = new int[n]; _lo = new Vector3[n]; _hi = new Vector3[n];
            Build(0, p.Length, 0);
        }

        void Build(int lo, int hi, int depth)
        {
            if (hi <= lo) return;
            var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue);
            for (int k = lo; k < hi; k++) { mn = Vector3.Min(mn, _p[_idx[k]]); mx = Vector3.Max(mx, _p[_idx[k]]); }
            int m0 = (lo + hi) / 2;
            _lo[m0] = mn; _hi[m0] = mx;
            if (hi - lo <= 1) return;
            // split on the widest axis of this range
            var e = mx - mn;
            int axis = e.X >= e.Y && e.X >= e.Z ? 0 : e.Y >= e.Z ? 1 : 2;
            int mid = (lo + hi) / 2;
            _axis[mid] = axis;
            Select(lo, hi - 1, mid, axis);
            Build(lo, mid, depth + 1);
            Build(mid + 1, hi, depth + 1);
        }

        float Key(int k, int axis) { var v = _p[_idx[k]]; return axis == 0 ? v.X : axis == 1 ? v.Y : v.Z; }

        /// <summary>Quickselect: the k-th element by the axis lands at position k.</summary>
        void Select(int lo, int hi, int k, int axis)
        {
            while (hi > lo)
            {
                float pivot = Key((lo + hi) / 2, axis);
                int i = lo, j = hi;
                while (i <= j)
                {
                    while (Key(i, axis) < pivot) i++;
                    while (Key(j, axis) > pivot) j--;
                    if (i <= j) { (_idx[i], _idx[j]) = (_idx[j], _idx[i]); i++; j--; }
                }
                if (k <= j) hi = j; else if (k >= i) lo = i; else return;
            }
        }

        static float BoxDist2(Vector3 q, Vector3 lo, Vector3 hi)
        {
            var d = Vector3.Max(Vector3.Max(lo - q, q - hi), Vector3.Zero);
            return d.LengthSquared();
        }

        public int Nearest(Vector3 q)
        {
            int best = -1; float bd = float.MaxValue;
            Span<(int lo, int hi)> stack = stackalloc (int, int)[128];
            int sp = 0;
            stack[sp++] = (0, _p.Length);
            while (sp > 0)
            {
                var (lo, hi) = stack[--sp];
                if (hi <= lo) continue;
                int mid = (lo + hi) / 2;
                if (BoxDist2(q, _lo[mid], _hi[mid]) >= bd) continue; // nothing in this branch can be closer
                var pm = _p[_idx[mid]];
                float d = Vector3.DistanceSquared(q, pm);
                if (d < bd) { bd = d; best = _idx[mid]; }
                if (hi - lo == 1) continue;
                int axis = _axis[mid];
                float diff = axis == 0 ? q.X - pm.X : axis == 1 ? q.Y - pm.Y : q.Z - pm.Z;
                var near = diff < 0 ? (lo, mid) : (mid + 1, hi);
                var far = diff < 0 ? (mid + 1, hi) : (lo, mid);
                if (sp < 126) { stack[sp++] = far; stack[sp++] = near; }
            }
            return Math.Max(best, 0);
        }
    }
}

/// <summary>Shared pieces of the analysis nodes: the mesh request for a part, surfaces as files, material values.</summary>
public abstract class SimNode : NodeType
{
	protected static readonly ParamDef MeshSize = new ParamDef("h", "Tamaño de elemento", ParamKind.Length, 0.0, 0.0, null, "0 = automático. Exacto (STEP): tetraedros cuadráticos. Vóxel: hexaedros, conviene que haya 3 o más en el espesor");

	protected static readonly ParamDef EOverride = new ParamDef("E", "Módulo de Young", ParamKind.Number, 0.0, 0.0, null, "MPa. 0 = el del material del proyecto");

	protected static readonly ParamDef NuOverride = new ParamDef("nu", "Coeficiente de Poisson", ParamKind.Number, 0.0, 0.0, 0.499, "0 = el del material");

	public override bool Heavy => true;

    public override string Category => "Simulación";

    public override string DefaultGroup => "analisis";

    public override IReadOnlyList<string> UsesSettings => ["material"];

    public override IReadOnlyList<PortDef> Outputs => [new("field", "Resultados", PortTypes.Field)];


    protected static GeometryKernel Kernel(EvalContext ctx) => ctx.KernelAs<GeometryKernel>();


    protected static Material Mat(EvalContext ctx) =>
        ctx.Settings.TryGetValue("material", out var id) ? Materials.Get(id) : Materials.All[0];

	protected static Dictionary<string, object> MeshSpec(EvalContext ctx, object part, double hParam)
	{
		if (part is BrepShape { Faces: >600 } brepShape)
		{
			float num = float.Parse(ctx.Settings["voxel_mm"], CultureInfo.InvariantCulture);
			part = brepShape.ToSolid(Kernel(ctx).LibraryFor(num), num);
		}
		if (part is BrepShape brepShape2)
		{
			double num2 = Vector3.Distance(brepShape2.Min, brepShape2.Max);
			double num3 = ((hParam > 0.0) ? hParam : Math.Clamp(num2 / 25.0, 0.3, 50.0));
			return new Dictionary<string, object>
			{
				["kind"] = "brep",
				["brep"] = brepShape2.Path,
				["h"] = num3
			};
		}
		Solid solid = (Solid)part;
		Vector3 vector = solid.Max - solid.Min;
		double num4 = ((hParam > 0.0) ? hParam : Math.Max(Vector3.Distance(solid.Min, solid.Max) / 70f, 0.25));
		double num5 = (double)(vector.X * vector.Y * vector.Z) / (num4 * num4 * num4);
		if (num5 > 600000.0)
		{
			num4 *= Math.Cbrt(num5 / 600000.0);
		}
		int num6 = Math.Max(1, (int)Math.Ceiling((double)vector.X / num4));
		int num7 = Math.Max(1, (int)Math.Ceiling((double)vector.Y / num4));
		int num8 = Math.Max(1, (int)Math.Ceiling((double)vector.Z / num4));
		byte[] array = new byte[num6 * num7 * num8];
		int num9 = 0;
		for (int i = 0; i < num8; i++)
		{
			for (int j = 0; j < num7; j++)
			{
				for (int k = 0; k < num6; k++)
				{
					Vector3 vecTestPoint = solid.Min + new Vector3(((float)k + 0.5f) * (float)num4, ((float)j + 0.5f) * (float)num4, ((float)i + 0.5f) * (float)num4);
					if (solid.Voxels.bIsInside(vecTestPoint))
					{
						array[(i * num7 + j) * num6 + k] = 1;
						num9++;
					}
				}
			}
		}
		if (num9 == 0)
		{
			throw new ArgumentException("La malla de cálculo no capta la pieza: reduce el tamaño de elemento");
		}
		string text = Kernel(ctx).NewWorkFile("fea", ".npy");
		WriteNpyBool(text, array, num8, num7, num6);
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		dictionary["kind"] = "voxel";
		dictionary["occupancy"] = text;
		dictionary["origin"] = new float[3]
		{
			solid.Min.X,
			solid.Min.Y,
			solid.Min.Z
		};
		dictionary["h"] = num4;
		return dictionary;
	}


    static void WriteNpyBool(string path, byte[] data, int nz, int ny, int nx)
    {
        var header = $"{{'descr': '|b1', 'fortran_order': False, 'shape': ({nz}, {ny}, {nx}), }}";
        int total = 10 + header.Length + 1;
        header = header.PadRight(header.Length + (64 - total % 64) % 64) + "\n";
        using var f = new BinaryWriter(File.Create(path));
        f.Write(new byte[] { 0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0 });
        f.Write((ushort)header.Length);
        f.Write(System.Text.Encoding.ASCII.GetBytes(header));
        f.Write(data);
    }


    /// <summary>Selected triangles of a surface as an EVS1 file for the engine.</summary>
    protected static string SurfaceFile(EvalContext ctx, TriSurface s)
    {
        if (s.SelectedCount == 0) throw new ArgumentException("Una de las superficies no tiene nada seleccionado");
        var path = Kernel(ctx).NewWorkFile("fea", ".evs");
        using var f = new BinaryWriter(File.Create(path));
        f.Write("EVS1"u8.ToArray());
        f.Write((uint)s.SelectedCount);
        for (int i = 0; i < s.A.Length; i++)
        {
            if (!s.Selected[i]) continue;
            foreach (var v in new[] { s.A[i], s.B[i], s.C[i] }) { f.Write(v.X); f.Write(v.Y); f.Write(v.Z); }
        }
        return path;
    }


    protected static (double E, double nu) Elastic(EvalContext ctx, NodeInputs i)
    {
        var m = Mat(ctx);
        double E = i.P("E") > 0 ? i.P("E") : m.E, nu = i.P("nu") > 0 ? i.P("nu") : m.Nu;
        if (E <= 0) throw new ArgumentException("El material no tiene módulo de Young: indícalo en el nodo");
        return (E, nu);
    }


    protected static (string field, string vtu) OutFiles(EvalContext ctx)
    {
        var f = Kernel(ctx).NewWorkFile("resultados", ".evf");
        return (f, Path.ChangeExtension(f, ".vtu"));
    }
}


public sealed class StaticAnalysisNode : SimNode
{

    public override string Id => "sim.static";

    public override string Label => "Estático lineal";

    public override string Description => "Tensiones y desplazamientos con material elástico lineal. Fija unas caras y carga otras (fuerza total en N y/o presión en MPa).";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("fx", "Fuerza X", ParamKind.Number, 0, Help: "N, repartida en las caras cargadas"),
        new("fy", "Fuerza Y", ParamKind.Number, 0, Help: "N"),
        new("fz", "Fuerza Z", ParamKind.Number, -1000, Help: "N"),
        new("p", "Presión", ParamKind.Number, 0, Help: "MPa, hacia dentro de la pieza"),
        new("fx2", "Fuerza X (carga 2)", ParamKind.Number, 0), new("fy2", "Fuerza Y (carga 2)", ParamKind.Number, 0), new("fz2", "Fuerza Z (carga 2)", ParamKind.Number, 0),
        new("p2", "Presión (carga 2)", ParamKind.Number, 0),
        MeshSize, EOverride, NuOverride,
        new("yield", "Límite elástico", ParamKind.Number, 0, 0, Help: "MPa. 0 = el del material"),
    ];

    public override IReadOnlyList<PortDef> Inputs =>
    [
        new("part", "Pieza", PortTypes.Part), new("fixed", "Caras fijas", PortTypes.Surface),
        new("load", "Caras cargadas", PortTypes.Surface), new("load2", "Carga 2", PortTypes.Surface, Optional: true),
    ];

	public override IReadOnlyList<PortDef> Outputs => Lista.De<PortDef>(new PortDef[2]
	{
		new PortDef("field", "Resultados", "field"),
		new PortDef("study", "Estudio", "study")
	});

	private StudySetup AsStudy(EvalContext ctx, NodeInputs i, double E, double nu)
	{
		List<StudyCondition> conds = new List<StudyCondition>
		{
			new StudyCondition
			{
				Id = "fijo",
				Name = "Caras fijas",
				Kind = "fijo"
			}
		};
		Dictionary<string, TriSurface> sel = new Dictionary<string, TriSurface> { ["fijo"] = i.Port<TriSurface>("fixed") };
		Load("carga", "Carga", i.Port<TriSurface>("load"), i.P("fx"), i.P("fy"), i.P("fz"), i.P("p"));
		TriSurface triSurface = i.Opt<TriSurface>("load2");
		if (triSurface != null)
		{
			Load("carga2", "Carga 2", triSurface, i.P("fx2"), i.P("fy2"), i.P("fz2"), i.P("p2"));
		}
		Material material = SimNode.Mat(ctx);
		return new StudySetup
		{
			Conditions = conds,
			Cases = [new StudyCase("Caso 1", 1.0, conds.Select((StudyCondition c) => c.Id).ToList())],
			Selected = sel,
			E = E,
			Nu = nu,
			Rho = material.Density,
			Yield = ((i.P("yield") > 0.0) ? i.P("yield") : material.Yield),
			H = i.P("h"),
			K = material.K,
			Cp = material.Cp,
			Alpha = material.Alpha
		};
		void Load(string id, string name, TriSurface surf, double x, double y, double z, double p)
		{
			if (x != 0.0 || y != 0.0 || z != 0.0)
			{
				conds.Add(new StudyCondition
				{
					Id = id,
					Name = name,
					Kind = "fuerza",
					Vector = new Vector3((float)x, (float)y, (float)z)
				});
				sel[id] = surf;
			}
			if (p != 0.0)
			{
				conds.Add(new StudyCondition
				{
					Id = id + "_p",
					Name = name + " (presión)",
					Kind = "presion",
					Value = p
				});
				sel[id + "_p"] = surf;
			}
		}
	}

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		(double E, double nu) tuple = SimNode.Elastic(ctx, i);
		double item = tuple.E;
		double item2 = tuple.nu;
		(string field, string vtu) tuple2 = SimNode.OutFiles(ctx);
		string item3 = tuple2.field;
		string item4 = tuple2.vtu;
		List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
		list.Add(new Dictionary<string, object>
		{
			["tris"] = SimNode.SurfaceFile(ctx, i.Port<TriSurface>("load")),
			["force"] = new double[3]
			{
				i.P("fx"),
				i.P("fy"),
				i.P("fz")
			},
			["pressure"] = i.P("p")
		});
		List<Dictionary<string, object>> list2 = list;
		TriSurface triSurface = i.Opt<TriSurface>("load2");
		if (triSurface != null)
		{
			list2.Add(new Dictionary<string, object>
			{
				["tris"] = SimNode.SurfaceFile(ctx, triSurface),
				["force"] = new double[3]
				{
					i.P("fx2"),
					i.P("fy2"),
					i.P("fz2")
				},
				["pressure"] = i.P("p2")
			});
		}
		JsonElement jsonElement = Engine.Shared.Call("fea.static", new Dictionary<string, object>
		{
			["mesh"] = SimNode.MeshSpec(ctx, i.Port<object>("part"), i.P("h")),
			["E"] = item,
			["nu"] = item2,
			["fixed"] = SimNode.SurfaceFile(ctx, i.Port<TriSurface>("fixed")),
			["loads"] = list2,
			["vtu"] = item4,
			["field"] = item3
		});
		NodeOutputs nodeOutputs = new NodeOutputs();
		nodeOutputs.Values["field"] = new SimField(item3)
		{
			VtuPath = item4
		};
		nodeOutputs.Values["study"] = AsStudy(ctx, i, item, item2);
		double num = jsonElement.GetProperty("max_von_mises_mpa").GetDouble();
		double num2 = ((i.P("yield") > 0.0) ? i.P("yield") : SimNode.Mat(ctx).Yield);
		nodeOutputs.Metrics["max_von_mises_mpa"] = Math.Round(num, 2);
		nodeOutputs.Metrics["max_displacement_mm"] = Math.Round(jsonElement.GetProperty("max_displacement_mm").GetDouble(), 5);
		if (num2 > 0.0 && num > 0.0)
		{
			nodeOutputs.Metrics["safety_factor"] = Math.Round(num2 / num, 3);
		}
		nodeOutputs.Metrics["elements"] = jsonElement.GetProperty("elements").GetInt32();
		nodeOutputs.Metrics["dofs"] = jsonElement.GetProperty("dofs").GetInt32();
		nodeOutputs.Metrics["loaded_area_mm2"] = Math.Round(jsonElement.GetProperty("loaded_area_mm2").GetDouble(), 2);
		nodeOutputs.Metrics["applied_force_n"] = Math.Round(jsonElement.GetProperty("applied_force_n").GetDouble(), 2);
		nodeOutputs.Metrics["reaction_error_pct"] = Math.Round(jsonElement.GetProperty("reaction_error_pct").GetDouble(), 4);
		nodeOutputs.Metrics["max_von_mises_gauss_mpa"] = Math.Round(jsonElement.GetProperty("max_von_mises_gauss_mpa").GetDouble(), 2);
		return nodeOutputs;
	}
}


public sealed class ModalAnalysisNode : SimNode
{
    public override string Id => "sim.modal";
    public override string Label => "Modal (frecuencias propias)";
    public override string Description => "Frecuencias y formas de los primeros modos. Sin caras fijas, la pieza va libre (se descartan los 6 modos de sólido rígido).";
    public override IReadOnlyList<ParamDef> Params =>
        [new("modes", "Número de modos", ParamKind.Integer, 6, 1, 30), MeshSize, EOverride, NuOverride,
         new("rho", "Densidad", ParamKind.Number, 0, 0, Help: "g/cm³. 0 = la del material")];
    public override IReadOnlyList<PortDef> Inputs => [new("part", "Pieza", PortTypes.Part), new("fixed", "Caras fijas", PortTypes.Surface, Optional: true)];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var (E, nu) = Elastic(ctx, i);
        double rho = (i.P("rho") > 0 ? i.P("rho") : Mat(ctx).Density) * 1e-9; // g/cm³ → t/mm³
        var (field, vtu) = OutFiles(ctx);
        var args = new Dictionary<string, object>
        {
            ["mesh"] = MeshSpec(ctx, i.Port<object>("part"), i.P("h")), ["E"] = E, ["nu"] = nu, ["rho"] = rho,
            ["modes"] = (int)i.P("modes"), ["vtu"] = vtu, ["field"] = field,
        };
        if (i.Opt<TriSurface>("fixed") is { } fx) args["fixed"] = SurfaceFile(ctx, fx);
        var r = Engine.Shared.Call("fea.modal", args);
        var o = new NodeOutputs();
        o.Values["field"] = new SimField(field) { VtuPath = vtu };
        int k = 1;
        foreach (var f in r.GetProperty("frequencies_hz").EnumerateArray()) o.Metrics[$"freq_{k++}_hz"] = Math.Round(f.GetDouble(), 2);
        o.Metrics["elements"] = r.GetProperty("elements").GetInt32();
        o.Metrics["dofs"] = r.GetProperty("dofs").GetInt32();
        return o;
    }
}

public sealed class ImportResultsNode : NodeType
{
    public override string Id => "sim.import_results";
    public override string Label => "Importar resultados";
    public override string Category => "Simulación";
    public override string DefaultGroup => "analisis";
    public override string Description => "Trae resultados de otra herramienta (VTU/VTK de ANSYS, Abaqus, ParaView…; también .inp o Nastran con meshio). Sus campos pueden gobernar lattices e isogrids.";
    public override IReadOnlyList<ParamDef> Params =>
        [new("path", "Fichero de resultados", ParamKind.Text, 0, DefaultText: ""), new("scale", "Escala a mm", ParamKind.Number, 1, 1e-6, Help: "1000 si el fichero está en metros")];
    public override IReadOnlyList<PortDef> Outputs => [new("field", "Resultados", PortTypes.Field)];

    static string Resolve(NodeInputs i)
    {
        return ProjectPaths.Resolve(i.T("path"), "el fichero de resultados");
    }

    public override string ExtraKey(NodeInputs i) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Resolve(i))))[..16];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var field = ctx.KernelAs<GeometryKernel>().NewWorkFile("resultados", ".evf");
        var r = Engine.Shared.Call("fea.read_results", new Dictionary<string, object> { ["path"] = Resolve(i), ["field"] = field, ["scale"] = i.P("scale") });
        var o = new NodeOutputs();
        o.Values["field"] = new SimField(field) { VtuPath = Resolve(i) };
        o.Metrics["points"] = r.GetProperty("points").GetInt32();
        o.Metrics["fields"] = r.GetProperty("fields").GetArrayLength();
        return o;
    }
}

public static class SimNodes
{
	public static void Register(NodeRegistry r)
	{
		r.Add(new StaticAnalysisNode());
		r.Add(new ModalAnalysisNode());
		r.Add(new AssemblyNode());
		r.Add(new ImportResultsNode());
		r.Add(new StudyNode());
		r.Add(new ValidationNode());
		r.Add(new TopologyNode());
		r.Add(new FluidTopologyNode());
	}
}

