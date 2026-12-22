using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>Base for nodes that output one solid on port "out".</summary>
public abstract class SolidNode : NodeType
{
    public const string SolidType = "solid";
    public override IReadOnlyList<PortDef> Outputs => [new("out", "Sólido", SolidType)];

    protected static readonly ParamDef X = new("x", "Posición X", ParamKind.Length, 0);
    protected static readonly ParamDef Y = new("y", "Posición Y", ParamKind.Length, 0);
    protected static readonly ParamDef Z = new("z", "Posición Z", ParamKind.Length, 0);

    protected static Library Lib(EvalContext ctx) =>
        ctx.KernelAs<GeometryKernel>().LibraryFor(float.Parse(ctx.Settings["voxel_mm"], CultureInfo.InvariantCulture));

    protected static float Voxel(EvalContext ctx) => float.Parse(ctx.Settings["voxel_mm"], CultureInfo.InvariantCulture);

    protected static NodeOutputs Result(Voxels v, TriSurface? source = null)
    {
        var s = new Solid(v) { Source = source };
        if (s.IsEmpty) { s.Dispose(); throw new InvalidOperationException("El resultado está vacío"); }
        var o = new NodeOutputs();
        o.Values["out"] = s;
        o.Metrics["volume_mm3"] = Math.Round(s.VolumeMm3, 1);
        o.Metrics["size_x_mm"] = Math.Round(s.Max.X - s.Min.X, 2);
        o.Metrics["size_y_mm"] = Math.Round(s.Max.Y - s.Min.Y, 2);
        o.Metrics["size_z_mm"] = Math.Round(s.Max.Z - s.Min.Z, 2);
        return o;
    }

    protected static Vector3 Pos(NodeInputs i) => new((float)i.P("x"), (float)i.P("y"), (float)i.P("z"));
}

public sealed class BoxNode : SolidNode
{

    public override int Version => 2;

    public override string Id => "geo.box";

    public override string Label => "Caja";

    public override string Category => "Primitivas";

    public override string Description => "Prisma rectangular centrado en (x, y) con la base en z.";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("sx", "Largo X", ParamKind.Length, 20, 0.01), new("sy", "Ancho Y", ParamKind.Length, 20, 0.01),
        new("sz", "Alto Z", ParamKind.Length, 20, 0.01), X, Y, Z,
    ];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Vector3 vector = new Vector3((float)i.P("sx"), (float)i.P("sy"), (float)i.P("sz"));
		Vector3 vector2 = SolidNode.Pos(i) + new Vector3(0f, 0f, vector.Z / 2f);
		Library libSet = SolidNode.Lib(ctx);
		Mesh mesh = new Mesh(libSet);
		Vector3 lo;
		Vector3 hi;
		try
		{
			lo = vector2 - vector / 2f;
			hi = vector2 + vector / 2f;
			Quad(C(0, 0, 0), C(0, 1, 0), C(1, 1, 0), C(1, 0, 0));
			Quad(C(0, 0, 1), C(1, 0, 1), C(1, 1, 1), C(0, 1, 1));
			Quad(C(0, 0, 0), C(1, 0, 0), C(1, 0, 1), C(0, 0, 1));
			Quad(C(1, 0, 0), C(1, 1, 0), C(1, 1, 1), C(1, 0, 1));
			Quad(C(1, 1, 0), C(0, 1, 0), C(0, 1, 1), C(1, 1, 1));
			Quad(C(0, 1, 0), C(0, 0, 0), C(0, 0, 1), C(0, 1, 1));
			Voxels v = new Voxels(libSet);
			v.PkRenderMesh(mesh);
			return SolidNode.Result(v);
		}
		finally
		{
			if (mesh != null)
			{
				((IDisposable)mesh).Dispose();
			}
		}
		Vector3 C(int x, int y, int z)
		{
			return new Vector3((x == 0) ? lo.X : hi.X, (y == 0) ? lo.Y : hi.Y, (z == 0) ? lo.Z : hi.Z);
		}
		void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
		{
			mesh.nAddTriangle(in a, in b, in c);
			mesh.nAddTriangle(in a, in c, in d);
		}
	}
}


public sealed class CylinderNode : SolidNode
{

    public override string Id => "geo.cylinder";

    public override string Label => "Cilindro";

    public override string Category => "Primitivas";

    public override string Description => "Cilindro macizo a lo largo de Z, con la base en (x, y, z).";

    public override IReadOnlyList<ParamDef> Params =>
        [new("d", "Diámetro", ParamKind.Length, 20, 0.01), new("h", "Altura", ParamKind.Length, 20, 0.01), X, Y, Z];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		float num = (float)i.P("d") / 2f;
		float num2 = (float)i.P("h");
		Vector3 vector = SolidNode.Pos(i);
		return SolidNode.Result(Pk.Implicit(SolidNode.Lib(ctx), new Sdf.Cylinder(vector, num, 0f, num2), Sdf.Bounds(vector - new Vector3(num, num, 0f), vector + new Vector3(num, num, num2), 2f * SolidNode.Voxel(ctx))));
	}
}


public sealed class TubeNode : SolidNode
{

    public override string Id => "geo.tube";

    public override string Label => "Tubo";

    public override string Category => "Primitivas";

    public override string Description => "Tubo a lo largo de Z: diámetro exterior, espesor de pared y longitud, con la base en (x, y, z).";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("d", "Diámetro exterior", ParamKind.Length, 20, 0.01), new("wall", "Pared", ParamKind.Length, 1, 0.01),
        new("h", "Longitud", ParamKind.Length, 50, 0.01), X, Y, Z,
    ];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		float num = (float)i.P("d") / 2f;
		float num2 = (float)i.P("wall");
		float num3 = (float)i.P("h");
		if (num2 >= num)
		{
			throw new ArgumentException($"La pared ({num2} mm) debe ser menor que el radio ({num} mm)");
		}
		Vector3 vector = SolidNode.Pos(i);
		return SolidNode.Result(Pk.Implicit(SolidNode.Lib(ctx), new Sdf.Cylinder(vector, num, num - num2, num3), Sdf.Bounds(vector - new Vector3(num, num, 0f), vector + new Vector3(num, num, num3), 2f * SolidNode.Voxel(ctx))));
	}
}


public sealed class SphereNode : SolidNode
{

    public override string Id => "geo.sphere";

    public override string Label => "Esfera";

    public override string Category => "Primitivas";

    public override string Description => "Esfera centrada en (x, y, z).";

    public override IReadOnlyList<ParamDef> Params => [new("d", "Diámetro", ParamKind.Length, 20, 0.01), X, Y, Z];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		float num = (float)i.P("d") / 2f;
		Vector3 vector = SolidNode.Pos(i);
		return SolidNode.Result(Pk.Implicit(SolidNode.Lib(ctx), new Sdf.Sphere(vector, num), Sdf.Bounds(vector - new Vector3(num), vector + new Vector3(num), 2f * SolidNode.Voxel(ctx))));
	}
}


public abstract class BooleanNode : SolidNode
{

    public override string Category => "Booleanas";

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef[2]
	{
		new PortDef("a", First, "solid"),
		new PortDef("b", Second, "solid")
	});

	protected virtual string First => "Pieza";

	protected virtual string Second => "Otra pieza";

    protected abstract Voxels Combine(Voxels a, Voxels b);

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i) =>
        Result(Combine(i.Port<Solid>("a").Voxels, i.Port<Solid>("b").Voxels));
}


public sealed class UnionNode : BooleanNode
{

    public override string Id => "geo.union";

    public override string Label => "Unión";

    public override string Description => "A ∪ B.";

	protected override Voxels Combine(Voxels a, Voxels b)
	{
		return a.PkUnion(b);
	}
}


public sealed class SubtractNode : BooleanNode
{
	protected override string Second => "Lo que se quita";

    public override string Id => "geo.subtract";

    public override string Label => "Resta";

    public override string Description => "A − B.";

	protected override Voxels Combine(Voxels a, Voxels b)
	{
		return a.PkSubtract(b.PkOffset(b.lib.fVoxelSize / 3f));
	}
}


public sealed class IntersectNode : BooleanNode
{

    public override string Id => "geo.intersect";

    public override string Label => "Intersección";

    public override string Description => "A ∩ B.";

	protected override Voxels Combine(Voxels a, Voxels b)
	{
		return a.PkIntersect(b);
	}
}


public abstract class ModifierNode : SolidNode
{
    public override string Category => "Modificadores";
    public override IReadOnlyList<PortDef> Inputs => [new("in", "Sólido", SolidType)];
}

public sealed class ShellNode : ModifierNode
{

    public override string Id => "geo.shell";

    public override string Label => "Vaciado";

    public override string Description => "Vacía el sólido dejando una pared hacia dentro; el hueco queda cerrado.";

    public override IReadOnlyList<ParamDef> Params => [new("t", "Pared", ParamKind.Length, 1, 0.01)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Voxels voxels = i.Port<Solid>("in").Voxels;
		using Voxels o = voxels.PkOffset(0f - (float)i.P("t"));
		return SolidNode.Result(voxels.PkSubtract(o));
	}
}


public sealed class OffsetNode : ModifierNode
{

    public override string Id => "geo.offset";

    public override string Label => "Offset";

    public override string Description => "Engorda (positivo) o adelgaza (negativo) el sólido.";

    public override IReadOnlyList<ParamDef> Params => [new("dist", "Distancia", ParamKind.Length, 1)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		return SolidNode.Result(i.Port<Solid>("in").Voxels.PkOffset((float)i.P("dist")));
	}
}


public sealed class FilletNode : ModifierNode
{

    public override string Id => "geo.fillet";

    public override string Label => "Redondeo";

    public override string Description => "Redondea aristas convexas y cóncavas con el radio dado.";

    public override IReadOnlyList<ParamDef> Params => [new("r", "Radio", ParamKind.Length, 1, 0.01)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		return SolidNode.Result(i.Port<Solid>("in").Voxels.PkTripleOffset((float)i.P("r")));
	}
}


public static class GeometryNodes
{
	public static void Register(NodeRegistry r)
	{
		NodeType[] array = new NodeType[28]
		{
			new BoxNode(),
			new CylinderNode(),
			new TubeNode(),
			new SphereNode(),
			new UnionNode(),
			new SubtractNode(),
			new IntersectNode(),
			new ShellNode(),
			new OffsetNode(),
			new FilletNode(),
			new ImportMeshNode(),
			new TransformNode(),
			new MirrorNode(),
			new LinearPatternNode(),
			new PolarPatternNode(),
			new TpmsNode(),
			new StrutLatticeNode(),
			new InfillNode(),
			new GradedLatticeNode(),
			new HomogenizeNode(),
			new OverhangNode(),
			new ThinWallsNode(),
			new SurfaceSelectNode(),
			new ThickenNode(),
			new CutBySurfaceNode(),
			new IsogridNode(),
			new ConformalLatticeNode(),
			new ManifoldNode()
		};
		foreach (NodeType t in array)
		{
			r.Add(t);
		}
		BrepNodes.Register(r);
		SimNodes.Register(r);
		PrepNodes.Register(r);
	}
}

