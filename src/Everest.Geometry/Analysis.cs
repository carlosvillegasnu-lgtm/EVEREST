using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>Analysis nodes measure the solid they receive. They output metrics (and sometimes a view), not geometry for the chain.</summary>
public abstract class AnalysisNode : NodeType
{
    public override string Category => "Análisis";
    public override string DefaultGroup => "analisis";
    public override IReadOnlyList<PortDef> Inputs => [new("in", "Sólido", SolidNode.SolidType)];

    protected static void Base(NodeOutputs o, Solid s)
    {
        o.Metrics["volume_mm3"] = Math.Round(s.VolumeMm3, 1);
        o.Metrics["size_x_mm"] = Math.Round(s.Max.X - s.Min.X, 2);
        o.Metrics["size_y_mm"] = Math.Round(s.Max.Y - s.Min.Y, 2);
        o.Metrics["size_z_mm"] = Math.Round(s.Max.Z - s.Min.Z, 2);
    }
}

/// <summary>
/// Downward-facing surface that is flatter than the critical angle (measured from the build plate) needs support in LPBF.
/// A face counts when its normal points down with angle to −Z below the critical angle; faces resting on the plate do not.
/// </summary>
public sealed class OverhangNode : AnalysisNode
{

    public override string Id => "ana.overhang";

    public override string Label => "Voladizos";

    public override string Description => "Mide la superficie que mira hacia abajo con menos inclinación que el ángulo crítico (necesita soporte). En el visor se colorea.";

    public override IReadOnlyList<ParamDef> Params => [new("angle", "Ángulo crítico (desde la placa)", ParamKind.Angle, 45, 1, 89)];

	public static (double overhang, double total) Measure(Mesh m, double angleDeg, double plateZ, double tol)
	{
		using (Trace.Lib("EVEREST", "medir voladizos"))
		{
			double num = Math.Cos(angleDeg * Math.PI / 180.0);
			double num2 = 0.0;
			double num3 = 0.0;
			for (int i = 0; i < m.nTriangleCount(); i++)
			{
				m.GetTriangle(i, out var vecA, out var vecB, out var vecC);
				Vector3 vector = Vector3.Cross(vecB - vecA, vecC - vecA);
				double num4 = vector.Length() / 2f;
				if (!(num4 <= 0.0))
				{
					num3 += num4;
					double num5 = (double)(0f - vector.Z) / (2.0 * num4);
					bool flag = (double)Math.Max(vecA.Z, Math.Max(vecB.Z, vecC.Z)) <= plateZ + tol;
					if (num5 > num && !flag)
					{
						num2 += num4;
					}
				}
			}
			return (overhang: num2, total: num3);
		}
	}

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		using Mesh m = solid.Voxels.PkMesh();
		(double overhang, double total) tuple = Measure(m, i.P("angle"), solid.Min.Z, 1.5 * (double)solid.Voxels.lib.fVoxelSize);
		double item = tuple.overhang;
		double item2 = tuple.total;
		NodeOutputs nodeOutputs = new NodeOutputs();
		AnalysisNode.Base(nodeOutputs, solid);
		nodeOutputs.Metrics["overhang_area_mm2"] = Math.Round(item, 1);
		nodeOutputs.Metrics["overhang_pct"] = ((item2 > 0.0) ? Math.Round(100.0 * item / item2, 2) : 0.0);
		return nodeOutputs;
	}
}


/// <summary>Walls thinner than t are what a morphological opening (shrink by t/2, grow by t/2) removes.</summary>
/// Walls thinner than about t/4 are below what this detects (and normally below the voxel size anyway).
public sealed class ThinWallsNode : AnalysisNode
{

    public override string Id => "ana.thin_walls";

    public override string Label => "Paredes finas";

    public override string Description => "Encuentra las zonas más finas que el espesor mínimo. En el visor se ven las zonas finas.";

    public override IReadOnlyList<ParamDef> Params => [new("tmin", "Espesor mínimo", ParamKind.Length, 0.8, 0.05)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		float num = (float)i.P("tmin") / 2f;
		using Voxels v = solid.Voxels.PkOffset(0f - num);
		using Voxels o = v.PkOffset(num);
		using Voxels v2 = solid.Voxels.PkSubtract(o);
		float num2 = num / 4f;
		using Voxels v3 = v2.PkOffset(0f - num2);
		Voxels voxels = v3.PkOffset(num2);
		NodeOutputs nodeOutputs = new NodeOutputs();
		AnalysisNode.Base(nodeOutputs, solid);
		Solid solid2 = new Solid(voxels);
		double volumeMm = solid2.VolumeMm3;
		nodeOutputs.Metrics["thin_volume_mm3"] = Math.Round(volumeMm, 1);
		nodeOutputs.Metrics["thin_pct"] = ((solid.VolumeMm3 > 0.0) ? Math.Round(100.0 * volumeMm / solid.VolumeMm3, 2) : 0.0);
		if (volumeMm > 0.0)
		{
			nodeOutputs.Values["view"] = solid2;
		}
		else
		{
			solid2.Dispose();
		}
		return nodeOutputs;
	}
}

