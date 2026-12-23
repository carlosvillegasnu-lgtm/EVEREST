using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Everest.Geometry;

/// <summary>
/// An exact body (OpenCascade B-rep) kept as a .brep file by the engine. Shown and picked through its tessellation,
/// whose triangles carry the face number, so a picked face is exactly an OpenCascade face. Becomes voxels only when it
/// meets a voxel operation, and that conversion is kept for reuse.
/// </summary>
public sealed class BrepShape : IDisposable
{
	private readonly Lazy<TriSurface> _surface;

	private Solid? _solid;

	private float _solidVoxel;

    public string Path { get; }

    public string TessPath { get; }

    public double VolumeMm3 { get; }

    public Vector3 Min { get; }

    public Vector3 Max { get; }

    public int Faces { get; }

    public bool Valid { get; }


    /// <summary>All faces, nothing selected; triangles know their face.</summary>
    public TriSurface Surface => _surface.Value;

	public BrepShape(JsonElement r)
	{
		BrepShape brepShape = this;
		Path = r.GetProperty("brep").GetString();
		TessPath = r.GetProperty("tess").GetString();
		VolumeMm3 = r.GetProperty("volume_mm3").GetDouble();
		Min = V("min");
		Max = V("max");
		Faces = r.GetProperty("faces").GetInt32();
		Valid = r.GetProperty("valid").GetBoolean();
		_surface = new Lazy<TriSurface>(() => ReadTess(brepShape.TessPath));
		Vector3 V(string k)
		{
			JsonElement property = r.GetProperty(k);
			return new Vector3((float)property[0].GetDouble(), (float)property[1].GetDouble(), (float)property[2].GetDouble());
		}
	}

	public BrepShape(string path, string tess, double volume, Vector3 min, Vector3 max, int faces, bool valid)
	{
		bool flag = valid;
		Path = path;
		TessPath = tess;
		VolumeMm3 = volume;
		Min = min;
		Max = max;
		Faces = faces;
		Valid = flag;
		_surface = new Lazy<TriSurface>(() => ReadTess(TessPath));
	}

	private static TriSurface ReadTess(string path)
	{
		BinaryReader f = new BinaryReader(File.OpenRead(path));
		try
		{
			if (new string(f.ReadChars(4)) != "EVT1")
			{
				throw new InvalidDataException("Teselado no válido");
			}
			int num = (int)f.ReadUInt32();
			Vector3[] array = new Vector3[num];
			Vector3[] array2 = new Vector3[num];
			Vector3[] array3 = new Vector3[num];
			for (int i = 0; i < num; i++)
			{
				array[i] = V();
				array2[i] = V();
				array3[i] = V();
			}
			int[] array4 = new int[num];
			for (int j = 0; j < num; j++)
			{
				array4[j] = f.ReadInt32();
			}
			float[] array5 = null;
			if (f.BaseStream.Length - f.BaseStream.Position >= (long)num * 36L)
			{
				array5 = new float[num * 9];
				for (int k = 0; k < array5.Length; k++)
				{
					array5[k] = f.ReadSingle();
				}
			}
			return new TriSurface(array, array2, array3, array4, new bool[num])
			{
				CornerNormals = array5
			};
		}
		finally
		{
			if (f != null)
			{
				((IDisposable)f).Dispose();
			}
		}
		Vector3 V()
		{
			return new Vector3(f.ReadSingle(), f.ReadSingle(), f.ReadSingle());
		}
	}

	public Solid ToSolid(Library lib, float voxel)
	{
		lock (this)
		{
			if (_solid != null && (double)Math.Abs(_solidVoxel - voxel) < 1E-06)
			{
				return _solid;
			}
			_solid?.Dispose();
			TriSurface surface = Surface;
			using Mesh mesh = new Mesh(lib);
			for (int i = 0; i < surface.A.Length; i++)
			{
				mesh.nAddTriangle(in surface.A[i], in surface.B[i], in surface.C[i]);
			}
			Voxels voxels = new Voxels(lib);
			voxels.PkRenderMesh(mesh);
			_solid = new Solid(voxels)
			{
				Source = surface
			};
			_solidVoxel = voxel;
			return _solid;
		}
	}


    /// <summary>Face numbers of a selection made on this same shape.</summary>
    public int[] FacesOf(TriSurface sel)
    {
        if (!ReferenceEquals(sel.A, Surface.A))
            throw new ArgumentException("La selección tiene que hacerse sobre esta misma forma B-rep (conecta el selector a su salida)");
        var ids = Enumerable.Range(0, sel.A.Length).Where(t => sel.Selected[t]).Select(t => sel.Face[t]).Where(f => f >= 0).Distinct().OrderBy(x => x).ToArray();
        if (ids.Length == 0) throw new ArgumentException("No hay caras seleccionadas");
        return ids;
    }


    public void Dispose() { _solid?.Dispose(); _solid = null; }
}


/// <summary>Base of nodes that produce an exact body through the engine.</summary>
public abstract class BrepNode : NodeType
{
    public override string Category => "B-rep exacto";
    public override IReadOnlyList<PortDef> Outputs => [new("out", "Sólido exacto", PortTypes.Brep)];

    protected static GeometryKernel Kernel(EvalContext ctx) => ctx.KernelAs<GeometryKernel>();

    protected static NodeOutputs Run(EvalContext ctx, string cmd, Dictionary<string, object?> args) => Run(ctx, cmd, args, out _);

    protected static NodeOutputs Run(EvalContext ctx, string cmd, Dictionary<string, object?> args, out JsonElement answer)
    {
        args["out"] = Kernel(ctx).NewWorkFile("brep", ".brep");
        answer = Engine.Shared.Call(cmd, args);
        var shape = new BrepShape(answer);
        if (shape.VolumeMm3 <= 0) throw new InvalidOperationException("El resultado está vacío");
        var o = new NodeOutputs();
        o.Values["out"] = shape;
        o.Metrics["volume_mm3"] = Math.Round(shape.VolumeMm3, 2);
        o.Metrics["size_x_mm"] = Math.Round(shape.Max.X - shape.Min.X, 3);
        o.Metrics["size_y_mm"] = Math.Round(shape.Max.Y - shape.Min.Y, 3);
        o.Metrics["size_z_mm"] = Math.Round(shape.Max.Z - shape.Min.Z, 3);
        o.Metrics["brep_faces"] = shape.Faces;
        o.Metrics["valid"] = shape.Valid ? 1 : 0;
        return o;
    }

    protected static readonly ParamDef X = new("x", "Posición X", ParamKind.Length, 0);
    protected static readonly ParamDef Y = new("y", "Posición Y", ParamKind.Length, 0);
    protected static readonly ParamDef Z = new("z", "Posición Z", ParamKind.Length, 0);
}

public sealed class BrepImportStepNode : BrepNode
{
    public override string Id => "brep.import_step";
    public override string Label => "STEP exacto";
    public override string Category => "Conectores";
    public override string Description => "Lee un STEP como sólido exacto (B-rep): sin convertirlo a malla. Sus caras se eligen tal cual y se puede volver a exportar a STEP.";
    public override IReadOnlyList<ParamDef> Params => [new("path", "Fichero STEP", ParamKind.Text, 0, DefaultText: "")];

    static string Resolve(NodeInputs i)
    {
        return ProjectPaths.Resolve(i.T("path"), "la ruta del STEP");
    }

    public override string ExtraKey(NodeInputs i) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Resolve(i))))[..16];
    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i) => Run(ctx, "brep.import_step", new() { ["path"] = Resolve(i) });
}

public sealed class BrepBoxNode : BrepNode
{

    public override string Id => "brep.box";

	public override string Label => "Caja";

    public override string Description => "Caja B-rep centrada en (x, y) con la base en z.";

    public override IReadOnlyList<ParamDef> Params =>
        [new("sx", "Largo X", ParamKind.Length, 20, 0.01), new("sy", "Ancho Y", ParamKind.Length, 20, 0.01), new("sz", "Alto Z", ParamKind.Length, 20, 0.01), X, Y, Z];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i) => Run(ctx, "brep.box", new()
        { ["sx"] = i.P("sx"), ["sy"] = i.P("sy"), ["sz"] = i.P("sz"), ["x"] = i.P("x"), ["y"] = i.P("y"), ["z"] = i.P("z") });
}


public sealed class BrepCylinderNode : BrepNode
{

    public override string Id => "brep.cylinder";

	public override string Label => "Cilindro";

    public override string Description => "Cilindro B-rep a lo largo de Z con la base en (x, y, z).";

    public override IReadOnlyList<ParamDef> Params =>
        [new("d", "Diámetro", ParamKind.Length, 20, 0.01), new("h", "Altura", ParamKind.Length, 20, 0.01), X, Y, Z];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i) => Run(ctx, "brep.cylinder", new()
        { ["d"] = i.P("d"), ["h"] = i.P("h"), ["x"] = i.P("x"), ["y"] = i.P("y"), ["z"] = i.P("z") });
}


public sealed class BrepMoveNode : BrepNode
{
	private static readonly ParamOption[] Pivots = new ParamOption[2]
	{
		new ParamOption("origen", "Origen (0,0,0)"),
		new ParamOption("centro", "Centro de la pieza")
	};

    public override string Id => "brep.move";

	public override string Label => "Transformar";

	public override int Version => 2;

	public override string Description => "Mueve, rota (en grados, X luego Y luego Z) y escala el sólido.";

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[8]
			{
				new ParamDef("dx", "Mover X", ParamKind.Length, 0.0),
				new ParamDef("dy", "Mover Y", ParamKind.Length, 0.0),
				new ParamDef("dz", "Mover Z", ParamKind.Length, 0.0),
				new ParamDef("rx", "Rotar X", ParamKind.Angle, 0.0),
				new ParamDef("ry", "Rotar Y", ParamKind.Angle, 0.0),
				new ParamDef("rz", "Rotar Z", ParamKind.Angle, 0.0),
				new ParamDef("scale", "Escala", ParamKind.Number, 1.0, 0.001, 1000.0),
				null
			};
			IReadOnlyList<ParamOption> pivots = Pivots;
			array[7] = new ParamDef("pivot", "Rotar y escalar respecto a", ParamKind.Text, 0.0, null, null, null, "centro", pivots);
			return Lista.De<ParamDef>(array);
		}
	}

    public override IReadOnlyList<PortDef> Inputs => [new("in", "Sólido exacto", PortTypes.Brep)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		return BrepNode.Run(ctx, "brep.move", new Dictionary<string, object>
		{
			["shape"] = i.Port<BrepShape>("in").Path,
			["dx"] = i.P("dx"),
			["dy"] = i.P("dy"),
			["dz"] = i.P("dz"),
			["rx"] = i.P("rx"),
			["ry"] = i.P("ry"),
			["rz"] = i.P("rz"),
			["scale"] = i.P("scale"),
			["centre"] = i.T("pivot") != "origen"
		});
	}
}


public sealed class BrepBooleanNode(string op, string label, string description) : BrepNode
{

    public override string Id => $"brep.{op}";

    public override string Label => label;

    public override string Description => description;

    public override IReadOnlyList<ParamDef> Params => [];

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef[2]
	{
		new PortDef("a", "Pieza", "brep"),
		new PortDef("b", (op == "subtract") ? "Lo que se quita" : "Otra pieza", "brep")
	});

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i) => Run(ctx, "brep.boolean", new()
        { ["a"] = i.Port<BrepShape>("a").Path, ["b"] = i.Port<BrepShape>("b").Path, ["op"] = op });
}


public sealed class BrepFilletNode : BrepNode
{
	private static readonly ParamOption[] Kinds = new ParamOption[2]
	{
		new ParamOption("redondeo", "Redondeo"),
		new ParamOption("chaflan", "Chaflán")
	};

    public override string Id => "brep.fillet";

	public override string Label => "Redondeo";

    public override string Description => "Redondea (o achaflana) las aristas de las caras elegidas, o todas si no se conecta selección.";

    public override IReadOnlyList<ParamDef> Params =>
        [new("r", "Radio / distancia", ParamKind.Length, 1, 0.01), new("kind", "Tipo", ParamKind.Text, 0, DefaultText: "redondeo", Options: Kinds)];

    public override IReadOnlyList<PortDef> Inputs => [new("in", "Sólido exacto", PortTypes.Brep), new("surf", "Caras", PortTypes.Surface, Optional: true)];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var shape = i.Port<BrepShape>("in");
        var sel = i.Opt<TriSurface>("surf");
        return Run(ctx, "brep.fillet", new()
        {
            ["shape"] = shape.Path, ["r"] = i.P("r"), ["chamfer"] = i.T("kind") == "chaflan",
            ["faces"] = sel is null ? null : shape.FacesOf(sel),
        });
    }
}


public sealed class BrepAllowanceNode : BrepNode
{
    public override string Id => "brep.allowance";
    public override string Label => "Sobreespesor de mecanizado";
    public override string Category => "Proceso";
    public override string DefaultGroup => "proceso";
    public override string Description => "Añade material sobre las caras elegidas (las que se mecanizan después) y mantiene el resto. Exacto, en B-rep.";
    public override IReadOnlyList<ParamDef> Params => [new("t", "Sobreespesor", ParamKind.Length, 1, 0.01)];
    public override IReadOnlyList<PortDef> Inputs => [new("in", "Sólido exacto", PortTypes.Brep), new("surf", "Caras a mecanizar", PortTypes.Surface)];
    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var shape = i.Port<BrepShape>("in");
        return Run(ctx, "brep.allowance", new() { ["shape"] = shape.Path, ["faces"] = shape.FacesOf(i.Port<TriSurface>("surf")), ["t"] = i.P("t") });
    }
}

public static class BrepNodes
{
	public static void Register(NodeRegistry r)
	{
		r.Add(new BrepImportStepNode());
		r.Add(new BrepBoxNode());
		r.Add(new BrepCylinderNode());
		r.Add(new BrepTubeNode());
		r.Add(new BrepSphereNode());
		r.Add(new BrepMoveNode());
		r.Add(new BrepRepeatNode(new MirrorNode(), "brep.mirror"));
		r.Add(new BrepRepeatNode(new LinearPatternNode(), "brep.pattern_linear"));
		r.Add(new BrepRepeatNode(new PolarPatternNode(), "brep.pattern_polar"));
		r.Add(new BrepBooleanNode("union", "Unión", "Une dos sólidos B-rep."));
		r.Add(new BrepBooleanNode("subtract", "Resta", "Resta B de A, en B-rep."));
		r.Add(new BrepBooleanNode("intersect", "Intersección", "Deja lo común a A y B, en B-rep."));
		r.Add(new BrepFilletNode());
		r.Add(new BrepAllowanceNode());
		r.Add(new RebuildNode());
		r.Add(new EncargoNode());
		r.Add(new GrasshopperNode());
		(string, string)[] array = new (string, string)[12]
		{
			("brep.box", "geo.box"),
			("brep.cylinder", "geo.cylinder"),
			("brep.tube", "geo.tube"),
			("brep.sphere", "geo.sphere"),
			("brep.move", "geo.transform"),
			("brep.union", "geo.union"),
			("brep.subtract", "geo.subtract"),
			("brep.intersect", "geo.intersect"),
			("brep.fillet", "geo.fillet"),
			("brep.mirror", "geo.mirror"),
			("brep.pattern_linear", "geo.pattern_linear"),
			("brep.pattern_polar", "geo.pattern_polar")
		};
		for (int i = 0; i < array.Length; i++)
		{
			var (exact, voxel) = array[i];
			r.Pair(exact, voxel);
		}
		Func<object, string, EvalContext, object> previous = r.Converter;
		r.Converter = (object v, string type, EvalContext ctx) =>
		{
			if (type == "solid" && v is BrepShape brepShape)
			{
				float num = float.Parse(ctx.Settings["voxel_mm"], CultureInfo.InvariantCulture);
				return brepShape.ToSolid(ctx.KernelAs<GeometryKernel>().LibraryFor(num), num);
			}
			return (previous != null) ? previous(v, type, ctx) : v;
		};
	}
}

