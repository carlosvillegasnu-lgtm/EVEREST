using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Everest.Core;
using PicoGK;

namespace Everest.Geometry;

public sealed class TopologyNode : SimNode
{
	private sealed class DensityGrid(float[] v, int nx, int ny, int nz, Vector3 origin, float h)
	{
		private float G(int x, int y, int z)
		{
			if ((uint)x >= (uint)nx || (uint)y >= (uint)ny || (uint)z >= (uint)nz)
			{
				return 0f;
			}
			return v[(z * ny + y) * nx + x];
		}

		public float At(Vector3 p)
		{
			Vector3 vector = (p - origin) / h - new Vector3(0.5f);
			int num = (int)MathF.Floor(vector.X);
			int num2 = (int)MathF.Floor(vector.Y);
			int num3 = (int)MathF.Floor(vector.Z);
			float num4 = vector.X - (float)num;
			float num5 = vector.Y - (float)num2;
			float num6 = vector.Z - (float)num3;
			float num7 = G(num, num2, num3) * (1f - num4) + G(num + 1, num2, num3) * num4;
			float num8 = G(num, num2 + 1, num3) * (1f - num4) + G(num + 1, num2 + 1, num3) * num4;
			float num9 = G(num, num2, num3 + 1) * (1f - num4) + G(num + 1, num2, num3 + 1) * num4;
			float num10 = G(num, num2 + 1, num3 + 1) * (1f - num4) + G(num + 1, num2 + 1, num3 + 1) * num4;
			return (num7 * (1f - num5) + num8 * num5) * (1f - num6) + (num9 * (1f - num5) + num10 * num5) * num6;
		}
	}

	public static readonly ParamOption[] Objectives = new ParamOption[2]
	{
		new ParamOption("rigidez", "Máxima rigidez a un volumen"),
		new ParamOption("masa", "Mínima masa con límites")
	};

	public static readonly ParamOption[] Builds = new ParamOption[6]
	{
		new ParamOption("+z", "+Z (hacia arriba)"),
		new ParamOption("-z", "−Z"),
		new ParamOption("+x", "+X"),
		new ParamOption("-x", "−X"),
		new ParamOption("+y", "+Y"),
		new ParamOption("-y", "−Y")
	};

	public static readonly ParamOption[] Symmetries = new ParamOption[8]
	{
		new ParamOption("", "Ninguna"),
		new ParamOption("x", "Plano YZ (espejo en X)"),
		new ParamOption("y", "Plano XZ (espejo en Y)"),
		new ParamOption("z", "Plano XY (espejo en Z)"),
		new ParamOption("xy", "X e Y"),
		new ParamOption("xz", "X y Z"),
		new ParamOption("yz", "Y y Z"),
		new ParamOption("xyz", "X, Y y Z")
	};

	public static readonly ConcurrentDictionary<string, (Vector3 Origin, float H)> LiveGrid = new ConcurrentDictionary<string, (Vector3, float)>();

	public override string Id => "opt.topology";

	public override string Label => "Optimización topológica";

	public override string Category => "Optimización";

	public override string Description => "Quita material del espacio de diseño donde no trabaja, con los apoyos, cargas y casos de un estudio. Minimiza la flexibilidad a un volumen dado, o la masa con un límite de tensión o desplazamiento. Puede obligar a que salga autoportante para LPBF.";

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[12];
			IReadOnlyList<ParamOption> objectives = Objectives;
			array[0] = new ParamDef("objective", "Objetivo", ParamKind.Text, 0.0, null, null, null, "rigidez", objectives);
			array[1] = new ParamDef("volume", "Volumen que queda", ParamKind.Number, 30.0, 2.0, 95.0, "% del espacio de diseño (objetivo de rigidez)");
			array[2] = new ParamDef("stress_limit", "Límite de tensión", ParamKind.Number, 0.0, 0.0, null, "MPa (von Mises). 0 = límite elástico / coeficiente de seguridad al minimizar masa; sin límite al maximizar rigidez");
			array[3] = new ParamDef("safety", "Coeficiente de seguridad", ParamKind.Number, 1.5, 1.0, 10.0);
			array[4] = new ParamDef("displacement_limit", "Límite de desplazamiento", ParamKind.Length, 0.0, 0.0, null, "Desplazamiento medio de las caras cargadas en la dirección de la carga. 0 = sin límite");
			array[5] = new ParamDef("min_member", "Espesor mínimo de barra", ParamKind.Length, 0.0, 0.0, null, "0 = tres celdas de la rejilla");
			array[6] = new ParamDef("overhang", "Autoportante (LPBF, 45°)", ParamKind.Bool, 1.0);
			objectives = Builds;
			array[7] = new ParamDef("build", "Dirección de construcción", ParamKind.Text, 0.0, null, null, null, "+z", objectives);
			objectives = Symmetries;
			array[8] = new ParamDef("symmetry", "Simetría", ParamKind.Text, 0.0, null, null, null, "", objectives);
			array[9] = new ParamDef("iterations", "Iteraciones", ParamKind.Integer, 80.0, 5.0, 400.0);
			array[10] = new ParamDef("cells", "Celdas de la rejilla", ParamKind.Integer, 30000.0, 1000.0, 400000.0, "Más celdas: más detalle y más tiempo (crece algo más que linealmente)");
			array[11] = new ParamDef("threshold", "Umbral de densidad", ParamKind.Number, 0.5, 0.1, 0.9);
			return Lista.De<ParamDef>(array);
		}
	}

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef[4]
	{
		new PortDef("design", "Espacio de diseño", "solid"),
		new PortDef("study", "Estudio", "study"),
		new PortDef("keep", "Zonas a conservar", "solid", Optional: true),
		new PortDef("exclude", "Zonas prohibidas", "solid", Optional: true)
	});

	public override IReadOnlyList<PortDef> Outputs => Lista.De<PortDef>(new PortDef("out", "Pieza optimizada", "solid"));

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid design = i.Port<Solid>("design");
		StudySetup studySetup = i.Port<StudySetup>("study");
		Solid keep = i.Opt<Solid>("keep");
		Solid excl = i.Opt<Solid>("exclude");
		if (studySetup.Type != "estatica")
		{
			throw new ArgumentException("La optimización topológica usa un estudio estático (este es de otro tipo)");
		}
		GeometryKernel geometryKernel = SimNode.Kernel(ctx);
		_ = design.Voxels.lib;
		Vector3 lo = design.Min;
		Vector3 vector = design.Max;
		if (keep != null)
		{
			lo = Vector3.Min(lo, keep.Min);
			vector = Vector3.Max(vector, keep.Max);
		}
		Vector3 vector2 = vector - lo;
		double h = Math.Cbrt((double)vector2.X * (double)vector2.Y * (double)vector2.Z / Math.Max(1000.0, i.P("cells")));
		int nx = Math.Max(2, (int)Math.Ceiling((double)vector2.X / h));
		int ny = Math.Max(2, (int)Math.Ceiling((double)vector2.Y / h));
		int num = Math.Max(2, (int)Math.Ceiling((double)vector2.Z / h));
		byte[] occ = new byte[nx * ny * num];
		int nDesign = 0;
		Parallel.For(0, num, (int z) =>
		{
			for (int j = 0; j < ny; j++)
			{
				for (int k = 0; k < nx; k++)
				{
					Vector3 vecTestPoint = lo + new Vector3(((float)k + 0.5f) * (float)h, ((float)j + 0.5f) * (float)h, ((float)z + 0.5f) * (float)h);
					byte b = 0;
					if (keep != null && keep.Voxels.bIsInside(vecTestPoint))
					{
						b = 2;
					}
					else if (design.Voxels.bIsInside(vecTestPoint) && (excl == null || !excl.Voxels.bIsInside(vecTestPoint)))
					{
						b = 1;
					}
					occ[(z * ny + j) * nx + k] = b;
					if (b == 1)
					{
						Interlocked.Increment(ref nDesign);
					}
				}
			}
		});
		if (nDesign == 0)
		{
			throw new ArgumentException("El espacio de diseño no tiene celdas libres: aumenta las celdas o revisa las zonas prohibidas");
		}
		string text = geometryKernel.NewWorkFile("topo", ".npy");
		Npy.WriteU8(text, occ, num, ny, nx);
		string text2 = geometryKernel.NewWorkFile("topo", ".npy");
		string value = geometryKernel.NewWorkFile("topo-vivo", ".npy");
		NodeProgress current = NodeProgress.Current;
		if (current != null)
		{
			LiveGrid[current.Node] = (lo, (float)h);
			current.Report("Preparando la rejilla", 0.0);
		}
		List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
		foreach (StudyCondition condition in studySetup.Conditions)
		{
			Dictionary<string, object> dictionary = new Dictionary<string, object>
			{
				["id"] = condition.Id,
				["name"] = condition.Name,
				["kind"] = condition.Kind,
				["value"] = condition.Value
			};
			if (condition.NeedsFaces)
			{
				TriSurface triSurface = studySetup.Selected[condition.Id];
				dictionary["tris"] = SimNode.SurfaceFile(ctx, triSurface);
				Vector3 vector3 = StudyText.Force(condition, triSurface, triSurface.Selected);
				dictionary["vector"] = new double[3] { vector3.X, vector3.Y, vector3.Z };
			}
			else
			{
				dictionary["vector"] = new double[3]
				{
					condition.Vector.X,
					condition.Vector.Y,
					condition.Vector.Z
				};
			}
			list.Add(dictionary);
		}
		string text3 = i.T("objective");
		double num2 = i.P("stress_limit");
		if (num2 <= 0.0 && text3 == "masa" && i.P("displacement_limit") <= 0.0)
		{
			if (studySetup.Yield <= 0.0)
			{
				throw new ArgumentException("Minimizar masa necesita un límite de tensión o de desplazamiento (el material no tiene límite elástico)");
			}
			num2 = studySetup.Yield / Math.Max(1.0, i.P("safety"));
		}
		Dictionary<string, object> dictionary2 = new Dictionary<string, object>();
		dictionary2["grid"] = text;
		dictionary2["origin"] = new float[3] { lo.X, lo.Y, lo.Z };
		dictionary2["h"] = h;
		dictionary2["E"] = studySetup.E;
		dictionary2["nu"] = studySetup.Nu;
		dictionary2["conditions"] = list;
		dictionary2["cases"] = studySetup.Cases.Select((StudyCase c) => new Dictionary<string, object>
		{
			["name"] = c.Name,
			["weight"] = c.Weight,
			["conditions"] = c.Conditions
		}).ToList();
		dictionary2["objective"] = text3;
		dictionary2["volume_fraction"] = i.P("volume") / 100.0;
		dictionary2["stress_limit"] = num2;
		dictionary2["displacement_limit"] = i.P("displacement_limit");
		dictionary2["min_member"] = ((i.P("min_member") > 0.0) ? i.P("min_member") : (3.0 * h));
		dictionary2["overhang"] = i.P("overhang") >= 0.5;
		dictionary2["build"] = i.T("build");
		dictionary2["symmetry"] = (from ch in i.T("symmetry")
			select ch.ToString()).ToArray();
		dictionary2["iterations"] = (int)i.P("iterations");
		dictionary2["out"] = text2;
		dictionary2["live"] = value;
		Dictionary<string, object> args = dictionary2;
		JsonElement jsonElement = Engine.Shared.Call("topo.optimize", args);
		(float[] data, int[] shape) tuple = Npy.ReadF4(text2);
		float[] item = tuple.data;
		int[] item2 = tuple.shape;
		DensityGrid dens = new DensityGrid(Blur(item, item2[0], item2[1], item2[2]), item2[2], item2[1], item2[0], lo, (float)h);
		float thr = (float)Math.Min(i.P("threshold"), jsonElement.GetProperty("threshold").GetDouble());
		Voxels voxels;
		using (Trace.Lib("EVEREST", "optimización: pieza lisa desde la densidad"))
		{
			using Voxels v = new Voxels(design.Voxels);
			if (keep != null)
			{
				v.PkAdd(keep.Voxels);
			}
			voxels = ParallelImplicit.Intersect(v, (Vector3 p) => (thr - dens.At(p)) * (float)h * 2.2f);
			if (keep != null)
			{
				voxels.PkAdd(keep.Voxels);
			}
		}
		NodeOutputs nodeOutputs = new NodeOutputs();
		Solid solid = new Solid(voxels);
		nodeOutputs.Values["out"] = solid;
		nodeOutputs.Metrics["volume_mm3"] = Math.Round(solid.VolumeMm3, 1);
		nodeOutputs.Metrics["size_x_mm"] = Math.Round(solid.Max.X - solid.Min.X, 2);
		nodeOutputs.Metrics["size_y_mm"] = Math.Round(solid.Max.Y - solid.Min.Y, 2);
		nodeOutputs.Metrics["size_z_mm"] = Math.Round(solid.Max.Z - solid.Min.Z, 2);
		nodeOutputs.Metrics["volume_design_pct"] = Math.Round(100.0 * solid.VolumeMm3 / Math.Max(design.VolumeMm3, 1E-09), 2);
		nodeOutputs.Metrics["iterations"] = jsonElement.GetProperty("iterations").GetInt32();
		nodeOutputs.Metrics["grid_cells"] = jsonElement.GetProperty("elements").GetInt32();
		nodeOutputs.Metrics["cell_mm"] = Math.Round(h, 3);
		nodeOutputs.Metrics["grayness_pct"] = Math.Round(100.0 * jsonElement.GetProperty("grayness").GetDouble(), 2);
		nodeOutputs.Metrics["density_volume_pct"] = Math.Round(100.0 * jsonElement.GetProperty("volume_fraction").GetDouble(), 2);
		nodeOutputs.Metrics["unsupported_removed_pct"] = Math.Round(100.0 * jsonElement.GetProperty("unsupported_removed").GetDouble(), 2);
		nodeOutputs.Metrics["threshold_used"] = Math.Round(thr, 2);
		if (!jsonElement.GetProperty("connected").GetBoolean())
		{
			nodeOutputs.Metrics["load_path_broken"] = 1.0;
		}
		nodeOutputs.Metrics["opt_seconds"] = Math.Round(jsonElement.GetProperty("seconds").GetDouble(), 1);
		int num3 = 0;
		foreach (JsonElement item3 in jsonElement.GetProperty("compliance_nmm").EnumerateArray())
		{
			nodeOutputs.Metrics["compliance_nmm@" + (studySetup.Cases.ElementAtOrDefault(num3++)?.Name ?? num3.ToString())] = Math.Round(item3.GetDouble(), 4);
		}
		num3 = 0;
		foreach (JsonElement item4 in jsonElement.GetProperty("max_displacement_mm").EnumerateArray())
		{
			nodeOutputs.Metrics["max_displacement_mm@" + (studySetup.Cases.ElementAtOrDefault(num3++)?.Name ?? num3.ToString())] = Math.Round(item4.GetDouble(), 5);
		}
		if (jsonElement.TryGetProperty("max_stress_mpa", out var value2))
		{
			nodeOutputs.Metrics["max_stress_mpa"] = Math.Round(value2.GetDouble(), 2);
			nodeOutputs.Metrics["stress_limit_mpa"] = Math.Round(num2, 2);
		}
		int arrayLength = jsonElement.GetProperty("warnings").GetArrayLength();
		if (arrayLength > 0)
		{
			nodeOutputs.Metrics["gravity_ignored"] = arrayLength;
		}
		JsonElement property = jsonElement.GetProperty("history");
		if (property.GetArrayLength() > 0)
		{
			nodeOutputs.Metrics["objective_first"] = Math.Round(property[0].GetProperty("compliance").GetDouble(), 4);
		}
		return nodeOutputs;
	}

	private static float[] Blur(float[] v, int nz, int ny, int nx)
	{
		float[] a = (float[])v.Clone();
		float[] b = new float[v.Length];
		int stride = default;
		int n = default;
		for (int axis = 0; axis < 3; axis++)
		{
			int num = 1;
			int sy = nx;
			int sz = nx * ny;
			ref int reference = ref stride;
			int num2;
			if (axis != 0)
			{
				num2 = ((axis == 1) ? sy : sz);
			}
			else
			{
				num2 = num;
			}
			reference = num2;
			ref int reference2 = ref n;
			int num3;
			if (axis != 0)
			{
				num3 = ((axis == 1) ? ny : nz);
			}
			else
			{
				num3 = nx;
			}
			reference2 = num3;
			Parallel.For(0, nz, (int z) =>
			{
				for (int i = 0; i < ny; i++)
				{
					for (int j = 0; j < nx; j++)
					{
						int num4 = z * sz + i * sy + j;
						int num5 = ((axis == 0) ? j : ((axis == 1) ? i : z));
						float num6 = ((num5 > 0) ? a[num4 - stride] : a[num4]);
						float num7 = ((num5 < n - 1) ? a[num4 + stride] : a[num4]);
						b[num4] = (num6 + 4f * a[num4] + num7) / 6f;
					}
				}
			});
			float[] array = b;
			float[] array2 = a;
			b = array2;
			a = array;
		}
		return a;
	}
}
