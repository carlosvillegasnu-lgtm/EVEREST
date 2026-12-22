using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Everest.Core;
using PicoGK;

namespace Everest.Geometry;

public sealed class RebuildNode : BrepNode
{
	private static readonly ParamOption[] Sides = new ParamOption[2]
	{
		new ParamOption("contener", "Contener la pieza (por fuera)"),
		new ParamOption("centrada", "Centrada (dentro y fuera)")
	};

	public override string Id => "brep.rebuild";

	public override int Version => 2;

	public override string Label => "Reconstruir superficie (STEP)";

	public override string Description => "Convierte una pieza de vóxeles (optimización topológica, malla importada) en un sólido exacto y liso que la contiene, exportable a STEP. La holgura decide cuánto puede separarse: más holgura, más suave; menos, más fiel al cálculo.";

	public override bool Heavy => true;

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[5]
			{
				new ParamDef("tolerance", "Holgura máxima", ParamKind.Length, 0.5, 0.05, 10.0),
				null,
				null,
				null,
				null
			};
			IReadOnlyList<ParamOption> sides = Sides;
			array[1] = new ParamDef("side", "Dónde", ParamKind.Text, 0.0, null, null, null, "contener", sides);
			array[2] = new ParamDef("patch", "Tamaño de parche", ParamKind.Length, 0.0, 0.0);
			array[3] = new ParamDef("smooth", "Suavizado previo", ParamKind.Length, 0.0, 0.0);
			array[4] = new ParamDef("max_patches", "Máximo de parches", ParamKind.Number, 8000.0, 200.0, 20000.0);
			return Lista.De<ParamDef>(array);
		}
	}

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef[2]
	{
		new PortDef("in", "Pieza", "solid"),
		new PortDef("design", "Espacio de diseño", "brep", Optional: true)
	});

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		BrepShape brepShape = i.Opt<BrepShape>("design");
		GeometryKernel k = BrepNode.Kernel(ctx);
		Library lib = solid.Voxels.lib;
		float fVoxelSize = lib.fVoxelSize;
		double num = Area(solid);
		double num2 = i.P("tolerance");
		double num3 = ((i.P("patch") > 0.0) ? i.P("patch") : Math.Max(Math.Sqrt(num / 2800.0), 3f * fVoxelSize));
		double num4 = ((i.P("smooth") > 0.0) ? i.P("smooth") : (0.47 * num3));
		double num5 = num / (num3 * num3);
		if (num5 > 1.3 * i.P("max_patches"))
		{
			throw new ArgumentException($"Harían falta unos {num5:0} parches de {num3:0.##} mm: aumenta el tamaño de parche o el máximo de parches");
		}
		if (num2 > 1.5 * num3)
		{
			throw new ArgumentException($"Una holgura de {num2:0.##} mm es demasiado para parches de {num3:0.##} mm: baja la holgura o sube el tamaño de parche");
		}
		float g = (float)Math.Max(fVoxelSize, Math.Min(num3 / 4.8, num4 / 1.8));
		float value = (float)(3.0 * num3 + 3.0 * num4 + num2);
		Vector3 lo = solid.Min;
		Vector3 vector = solid.Max;
		if (brepShape != null)
		{
			lo = Vector3.Min(lo, brepShape.Min);
			vector = Vector3.Max(vector, brepShape.Max);
		}
		lo -= new Vector3(value);
		vector += new Vector3(value);
		Vector3 vector2 = vector - lo;
		double num6 = (double)vector2.X * (double)vector2.Y * (double)vector2.Z / (double)(g * g * g);
		if (num6 > 25000000.0)
		{
			g *= (float)Math.Cbrt(num6 / 25000000.0);
		}
		int nx = (int)Math.Ceiling(vector2.X / g);
		int ny = (int)Math.Ceiling(vector2.Y / g);
		int nz = (int)Math.Ceiling(vector2.Z / g);
		Vector3 first = lo + new Vector3(g / 2f);
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		dictionary["field"] = Sample(solid);
		dictionary["origin"] = new float[3] { first.X, first.Y, first.Z };
		dictionary["g"] = g;
		dictionary["patch"] = num3;
		dictionary["smooth"] = num4;
		dictionary["auto"] = i.P("smooth") <= 0.0;
		dictionary["tolerance"] = num2;
		dictionary["centred"] = i.T("side") == "centrada";
		dictionary["out"] = k.NewWorkFile("brep", ".brep");
		Dictionary<string, object> dictionary2 = dictionary;
		Solid solid2 = brepShape?.ToSolid(lib, fVoxelSize);
		if (brepShape != null)
		{
			dictionary2["design"] = brepShape.Path;
			dictionary2["design_field"] = Sample(solid2);
		}
		JsonElement r = Engine.Shared.Call("brep.rebuild", dictionary2);
		BrepShape brepShape2 = new BrepShape(r);
		if (brepShape2.VolumeMm3 <= 0.0)
		{
			throw new InvalidOperationException("La superficie reconstruida está vacía: reduce el suavizado o el tamaño de parche");
		}
		NodeOutputs nodeOutputs = new NodeOutputs();
		nodeOutputs.Values["out"] = brepShape2;
		nodeOutputs.Metrics["volume_mm3"] = Math.Round(brepShape2.VolumeMm3, 1);
		nodeOutputs.Metrics["size_x_mm"] = Math.Round(brepShape2.Max.X - brepShape2.Min.X, 2);
		nodeOutputs.Metrics["size_y_mm"] = Math.Round(brepShape2.Max.Y - brepShape2.Min.Y, 2);
		nodeOutputs.Metrics["size_z_mm"] = Math.Round(brepShape2.Max.Z - brepShape2.Min.Z, 2);
		nodeOutputs.Metrics["volume_change_pct"] = Math.Round(100.0 * (brepShape2.VolumeMm3 / Math.Max(solid.VolumeMm3, 1E-09) - 1.0), 2);
		nodeOutputs.Metrics["gap_min_mm"] = Math.Round(D("gap_min_mm"), 3);
		nodeOutputs.Metrics["gap_mean_mm"] = Math.Round(D("gap_mean_mm"), 3);
		nodeOutputs.Metrics["gap_max_mm"] = Math.Round(D("gap_max_mm"), 3);
		using (Trace.Lib("EVEREST", "comprobar la contención con vóxeles"))
		{
			float[] sdf = Npy.ReadF4(r.GetProperty("reference").GetString()).data;
			Solid solid3 = brepShape2.ToSolid(lib, fVoxelSize);
			using Voxels v = ((solid2 != null) ? solid2.Voxels.PkDuplicate() : solid3.Voxels.PkOffset((float)num2 + 3f * fVoxelSize));
			using Voxels v2 = ParallelImplicit.Intersect(v, (Vector3 p) => Trilinear(sdf, nx, ny, nz, (p - first) / g));
			double num7 = Math.Max(Solid.MeasureVolume(v2), 1E-09);
			using Voxels v3 = v2.PkSubtract(solid3.Voxels);
			using Voxels v4 = v3.PkOffset((0f - fVoxelSize) / 2f);
			using Voxels v5 = solid.Voxels.PkSubtract(solid3.Voxels);
			using Voxels v6 = v5.PkOffset((0f - fVoxelSize) / 2f);
			nodeOutputs.Metrics["reference_out_pct"] = Math.Round(100.0 * Solid.MeasureVolume(v4) / num7, 2);
			nodeOutputs.Metrics["original_out_pct"] = Math.Round(100.0 * Solid.MeasureVolume(v6) / Math.Max(solid.VolumeMm3, 1E-09), 2);
		}
		nodeOutputs.Metrics["patch_mm"] = Math.Round(num3, 3);
		nodeOutputs.Metrics["smooth_mm"] = Math.Round(D("smooth_used"), 3);
		nodeOutputs.Metrics["patches"] = D("patches");
		nodeOutputs.Metrics["brep_faces"] = brepShape2.Faces;
		nodeOutputs.Metrics["g2_pct"] = Math.Round(D("g2_pct"), 1);
		nodeOutputs.Metrics["angle_p95_deg"] = Math.Round(D("angle_p95_deg"), 2);
		nodeOutputs.Metrics["angle_max_deg"] = Math.Round(D("angle_max_deg"), 2);
		nodeOutputs.Metrics["pieces"] = r.GetProperty("solids").GetInt32();
		nodeOutputs.Metrics["valid"] = (brepShape2.Valid ? 1 : 0);
		return nodeOutputs;
		double D(string n)
		{
			return r.GetProperty(n).GetDouble();
		}
		string Sample(Solid s)
		{
			string text = k.NewWorkFile("superficie", ".npy");
			Npy.WriteF4(text, Coverage(s, lo, g, nx, ny, nz), nz, ny, nx);
			return text;
		}
	}

	private static float Trilinear(float[] v, int nx, int ny, int nz, Vector3 q)
	{
		int num = Math.Clamp((int)MathF.Floor(q.X), 0, nx - 2);
		int num2 = Math.Clamp((int)MathF.Floor(q.Y), 0, ny - 2);
		int num3 = Math.Clamp((int)MathF.Floor(q.Z), 0, nz - 2);
		float fx = Math.Clamp(q.X - (float)num, 0f, 1f);
		float num4 = Math.Clamp(q.Y - (float)num2, 0f, 1f);
		float num5 = Math.Clamp(q.Z - (float)num3, 0f, 1f);
		long num6 = ((long)num3 * (long)ny + num2) * nx + num;
		long num7 = nx;
		long num8 = (long)nx * (long)ny;
		float num9 = L(num6) + num4 * (L(num6 + num7) - L(num6));
		float num10 = L(num6 + num8) + num4 * (L(num6 + num8 + num7) - L(num6 + num8));
		return num9 + num5 * (num10 - num9);
		float L(long a)
		{
			return v[a] + fx * (v[a + 1] - v[a]);
		}
	}

	private static double Area(Solid s)
	{
		using Mesh mesh = s.Voxels.PkMesh();
		double num = 0.0;
		for (int i = 0; i < mesh.nTriangleCount(); i++)
		{
			mesh.GetTriangle(i, out var vecA, out var vecB, out var vecC);
			num += (double)(Vector3.Cross(vecB - vecA, vecC - vecA).Length() / 2f);
		}
		return num;
	}

	private static float[] Coverage(Solid s, Vector3 lo, float g, int nx, int ny, int nz)
	{
		float h;
		using (Trace.Lib("EVEREST", "muestrear la pieza desde los vóxeles"))
		{
			SdfStack sdfStack = new SdfStack(s.Voxels);
			double[] array = new double[(long)nx * (long)ny * nz];
			h = sdfStack.H;
			(int, float)[][] array2 = Split(sdfStack.Nx, sdfStack.X0, lo.X, nx);
			(int, float)[][] array3 = Split(sdfStack.Ny, sdfStack.Y0, lo.Y, ny);
			(int, float)[][] array4 = Split(sdfStack.Nz, sdfStack.Z0, lo.Z, nz);
			double[] array5 = new double[nx * ny];
			for (int i = 0; i < sdfStack.Nz; i++)
			{
				EvalCancel.Check();
				if (array4[i].Length == 0)
				{
					continue;
				}
				float[] array6 = sdfStack.Slice(i);
				Array.Clear(array5);
				(int, float)[] array7;
				for (int j = 0; j < sdfStack.Ny; j++)
				{
					array7 = array3[j];
					for (int k = 0; k < array7.Length; k++)
					{
						(int, float) tuple = array7[k];
						int item = tuple.Item1;
						float item2 = tuple.Item2;
						for (int l = 0; l < sdfStack.Nx; l++)
						{
							float num = Math.Clamp(0.5f - array6[j * sdfStack.Nx + l] / h, 0f, 1f);
							if (!(num <= 0f))
							{
								(int, float)[] array8 = array2[l];
								for (int m = 0; m < array8.Length; m++)
								{
									var (num2, num3) = array8[m];
									array5[item * nx + num2] += num * num3 * item2;
								}
							}
						}
					}
				}
				array7 = array4[i];
				for (int k = 0; k < array7.Length; k++)
				{
					(int, float) tuple3 = array7[k];
					int item3 = tuple3.Item1;
					float item4 = tuple3.Item2;
					for (int n = 0; n < array5.Length; n++)
					{
						if (array5[n] > 0.0)
						{
							array[(long)item3 * (long)nx * ny + n] += array5[n] * (double)item4;
						}
					}
				}
			}
			return Array.ConvertAll(array, (double v) => (float)Math.Min(1.0, v));
		}
		(int c, float w)[][] Split(int num4, float x0, float o, int num8)
		{
			(int, float)[][] array9 = new (int, float)[num4][];
			for (int num5 = 0; num5 < num4; num5++)
			{
				float a = (x0 + (float)num5 * h - h / 2f - o) / g;
				float b = a + h / g;
				int num6 = (int)MathF.Floor(a);
				int num7 = (int)MathF.Floor(b - 1E-05f);
				array9[num5] = (from c in Enumerable.Range(num6, num7 - num6 + 1)
					where c >= 0 && c < num8
					select (c: c, Math.Min(b, c + 1) - Math.Max(a, c))).ToArray();
			}
			return array9;
		}
	}
}
