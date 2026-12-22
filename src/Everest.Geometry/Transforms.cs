using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>Moves, rotates, mirrors and repeats solids. They go through an exact surface mesh of the solid,
/// so the only change in shape is the voxel resolution itself.</summary>
internal static class MeshOps
{
	public static Voxels Render(Library lib, Mesh m)
	{
		Voxels voxels = new Voxels(lib);
		voxels.PkRenderMesh(m);
		return voxels;
	}


    public static Vector3 Center(Solid s) => (s.Min + s.Max) / 2;


    public static Matrix4x4 Rotation(double rx, double ry, double rz) =>
        Matrix4x4.CreateRotationX((float)(rx * Math.PI / 180)) *
        Matrix4x4.CreateRotationY((float)(ry * Math.PI / 180)) *
        Matrix4x4.CreateRotationZ((float)(rz * Math.PI / 180));


    public static Vector3 Axis(string a) => a switch { "x" => Vector3.UnitX, "y" => Vector3.UnitY, _ => Vector3.UnitZ };
}


public sealed class TransformNode : ModifierNode
{
	private static readonly ParamOption[] Pivots = new ParamOption[2]
	{
		new ParamOption("origen", "Origen (0,0,0)"),
		new ParamOption("centro", "Centro de la pieza")
	};

    public override string Id => "geo.transform";

    public override string Label => "Transformar";

    public override string Category => "Transformar y repetir";

    public override string Description => "Mueve, rota (en grados, X luego Y luego Z) y escala el sólido.";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("dx", "Mover X", ParamKind.Length, 0), new("dy", "Mover Y", ParamKind.Length, 0), new("dz", "Mover Z", ParamKind.Length, 0),
        new("rx", "Rotar X", ParamKind.Angle, 0), new("ry", "Rotar Y", ParamKind.Angle, 0), new("rz", "Rotar Z", ParamKind.Angle, 0),
        new("scale", "Escala", ParamKind.Number, 1, 0.001, 1000),
        new("pivot", "Rotar y escalar respecto a", ParamKind.Text, 0, DefaultText: "centro", Options: Pivots),
    ];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		Vector3 vector = ((i.T("pivot") == "origen") ? Vector3.Zero : MeshOps.Center(solid));
		Matrix4x4 matTrans = Matrix4x4.CreateTranslation(-vector) * Matrix4x4.CreateScale((float)i.P("scale")) * MeshOps.Rotation(i.P("rx"), i.P("ry"), i.P("rz")) * Matrix4x4.CreateTranslation(vector) * Matrix4x4.CreateTranslation((float)i.P("dx"), (float)i.P("dy"), (float)i.P("dz"));
		using Mesh mesh = solid.Voxels.PkMesh();
		using Mesh m = mesh.mshCreateTransformed(matTrans);
		return SolidNode.Result(MeshOps.Render(SolidNode.Lib(ctx), m));
	}
}


public sealed class MirrorNode : ModifierNode
{
	private static readonly ParamOption[] Planes = new ParamOption[3]
	{
		new ParamOption("yz", "Plano YZ (refleja X)"),
		new ParamOption("xz", "Plano XZ (refleja Y)"),
		new ParamOption("xy", "Plano XY (refleja Z)")
	};

    public override string Id => "geo.mirror";

    public override string Label => "Simetría";

    public override string Category => "Transformar y repetir";

    public override string Description => "Refleja el sólido respecto a un plano; puede conservar el original y unirlos.";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("plane", "Plano", ParamKind.Text, 0, DefaultText: "yz", Options: Planes),
        new("at", "Posición del plano", ParamKind.Length, 0),
        new("keep", "Conservar el original", ParamKind.Bool, 1),
    ];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		string text = i.T("plane");
		Vector3 vector;
		if (text == "xz")
		{
			vector = Vector3.UnitY;
		}
		else
		{
			vector = ((!(text == "xy")) ? Vector3.UnitX : Vector3.UnitZ);
		}
		Vector3 vector2 = vector;
		using Mesh mesh = solid.Voxels.PkMesh();
		using Mesh m = mesh.mshCreateMirrored(vector2 * (float)i.P("at"), vector2);
		Voxels v = MeshOps.Render(SolidNode.Lib(ctx), m);
		if (i.P("keep") >= 0.5)
		{
			v.PkAdd(solid.Voxels);
		}
		return SolidNode.Result(v);
	}
}


public sealed class LinearPatternNode : ModifierNode
{

    public override string Id => "geo.pattern_linear";

    public override string Label => "Patrón lineal";

    public override string Category => "Transformar y repetir";

    public override string Description => "Repite el sólido N veces con un paso fijo y une todas las copias.";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("count", "Copias (incluida la original)", ParamKind.Integer, 3, 1, 200),
        new("dx", "Paso X", ParamKind.Length, 20), new("dy", "Paso Y", ParamKind.Length, 0), new("dz", "Paso Z", ParamKind.Length, 0),
    ];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		Vector3 vector = new Vector3((float)i.P("dx"), (float)i.P("dy"), (float)i.P("dz"));
		using Mesh mesh = solid.Voxels.PkMesh();
		Voxels v = solid.Voxels.PkDuplicate();
		for (int j = 1; j < (int)i.P("count"); j++)
		{
			using Mesh m = mesh.mshCreateTransformed(Matrix4x4.CreateTranslation(vector * j));
			using Voxels o = MeshOps.Render(SolidNode.Lib(ctx), m);
			v.PkAdd(o);
		}
		return SolidNode.Result(v);
	}
}


public sealed class PolarPatternNode : ModifierNode
{
	private static readonly ParamOption[] Axes = new ParamOption[3]
	{
		new ParamOption("z", "Eje Z"),
		new ParamOption("x", "Eje X"),
		new ParamOption("y", "Eje Y")
	};

    public override string Id => "geo.pattern_polar";

    public override string Label => "Patrón polar";

    public override string Category => "Transformar y repetir";

    public override string Description => "Repite el sólido N veces girando alrededor de un eje; con 360° las copias se reparten en la vuelta completa.";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("count", "Copias (incluida la original)", ParamKind.Integer, 6, 1, 360),
        new("angle", "Ángulo total", ParamKind.Angle, 360, -360, 360),
        new("axis", "Eje", ParamKind.Text, 0, DefaultText: "z", Options: Axes),
        new("cx", "Centro X", ParamKind.Length, 0), new("cy", "Centro Y", ParamKind.Length, 0), new("cz", "Centro Z", ParamKind.Length, 0),
    ];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		int num = (int)i.P("count");
		double num2 = i.P("angle");
		double num3;
		if (Math.Abs(Math.Abs(num2) - 360.0) < 1E-09)
		{
			num3 = num2 / (double)num;
		}
		else
		{
			num3 = ((num > 1) ? (num2 / (double)(num - 1)) : 0.0);
		}
		Vector3 vector = new Vector3((float)i.P("cx"), (float)i.P("cy"), (float)i.P("cz"));
		Vector3 axis = MeshOps.Axis(i.T("axis"));
		using Mesh mesh = solid.Voxels.PkMesh();
		Voxels v = solid.Voxels.PkDuplicate();
		for (int j = 1; j < num; j++)
		{
			Matrix4x4 matTrans = Matrix4x4.CreateTranslation(-vector) * Matrix4x4.CreateFromAxisAngle(axis, (float)(num3 * (double)j * Math.PI / 180.0)) * Matrix4x4.CreateTranslation(vector);
			using Mesh m = mesh.mshCreateTransformed(matTrans);
			using Voxels o = MeshOps.Render(SolidNode.Lib(ctx), m);
			v.PkAdd(o);
		}
		return SolidNode.Result(v);
	}
}

