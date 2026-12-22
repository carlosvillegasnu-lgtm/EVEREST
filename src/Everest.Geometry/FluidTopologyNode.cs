using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Everest.Core;
using PicoGK;

namespace Everest.Geometry;

public sealed class FluidTopologyNode : SimNode
{
	private sealed class DensityField(float[] v, int nx, int ny, int nz, Vector3 origin, float h)
	{
		private float G(int x, int y, int z)
		{
			if ((uint)x < (uint)nx && (uint)y < (uint)ny && (uint)z < (uint)nz)
			{
				return v[(z * ny + y) * nx + x];
			}
			return 0f;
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
		new ParamOption("perdida", "Mínima pérdida de carga"),
		new ParamOption("termico", "Placa fría: mínima temperatura")
	};

	public override string Id => "opt.fluid_topology";

	public override string Label => "Optimización topológica de fluidos";

	public override string Category => "Optimización";

	public override string Description => "Dibuja los canales dentro del espacio de diseño: mínima pérdida de carga a un volumen de fluido, o placa fría (mínima temperatura de las caras calientes con un límite de pérdida de carga). Usa las entradas, salidas y el calor de un estudio CFD hecho sobre el espacio de diseño. Flujo laminar (Stokes): valida después con un CFD.";

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[10];
			IReadOnlyList<ParamOption> objectives = Objectives;
			array[0] = new ParamDef("objective", "Objetivo", ParamKind.Text, 0.0, null, null, null, "perdida", objectives);
			array[1] = new ParamDef("volume", "Volumen de fluido", ParamKind.Number, 30.0, 2.0, 100.0, "% del espacio de diseño que puede ser fluido (100 = sin límite en placa fría)");
			array[2] = new ParamDef("pressure_limit", "Pérdida de carga máxima", ParamKind.Number, 0.0, 0.0, null, "Pa, placa fría. 0 = el doble de la del diseño de partida");
			array[3] = new ParamDef("min_member", "Espesor mínimo", ParamKind.Length, 0.0, 0.0, null, "De canal y de pared, mm. 0 = tres celdas");
			array[4] = new ParamDef("overhang", "Techos autoportantes (LPBF, 45°)", ParamKind.Bool, 1.0);
			objectives = TopologyNode.Builds;
			array[5] = new ParamDef("build", "Dirección de construcción", ParamKind.Text, 0.0, null, null, null, "+z", objectives);
			objectives = TopologyNode.Symmetries;
			array[6] = new ParamDef("symmetry", "Simetría", ParamKind.Text, 0.0, null, null, null, "", objectives);
			array[7] = new ParamDef("iterations", "Iteraciones", ParamKind.Integer, 60.0, 5.0, 400.0);
			array[8] = new ParamDef("cells", "Celdas de la rejilla", ParamKind.Integer, 15000.0, 500.0, 300000.0, "Cada iteración resuelve el flujo entero: más celdas, más tiempo");
			array[9] = new ParamDef("threshold", "Umbral de densidad", ParamKind.Number, 0.5, 0.1, 0.9);
			return Lista.De<ParamDef>(array);
		}
	}

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef[2]
	{
		new PortDef("design", "Espacio de diseño", "solid"),
		new PortDef("study", "Estudio CFD", "study")
	});

	public override IReadOnlyList<PortDef> Outputs => Lista.De<PortDef>(new PortDef[2]
	{
		new PortDef("out", "Pieza con canales", "solid"),
		new PortDef("fluid", "Canales (fluido)", "solid")
	});

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid design = i.Port<Solid>("design");
		StudySetup st = i.Port<StudySetup>("study");
		if (!Cfd.IsCfd(st.Type))
		{
			throw new ArgumentException("Conecta un estudio CFD (laminar o con calor) hecho sobre el espacio de diseño");
		}
		string value = i.T("objective");
		GeometryKernel geometryKernel = SimNode.Kernel(ctx);
		Vector3 lo = design.Min;
		Vector3 max = design.Max;
		Vector3 vector = max - lo;
		double h = Math.Cbrt((double)vector.X * (double)vector.Y * (double)vector.Z / Math.Max(500.0, i.P("cells")));
		lo -= new Vector3((float)h);
		vector = max + new Vector3((float)h) - lo;
		int nx = (int)Math.Ceiling((double)vector.X / h);
		int ny = (int)Math.Ceiling((double)vector.Y / h);
		int num = (int)Math.Ceiling((double)vector.Z / h);
		byte[] occ = new byte[nx * ny * num];
		Parallel.For(0, num, (int z) =>
		{
			for (int j = 0; j < ny; j++)
			{
				for (int k = 0; k < nx; k++)
				{
					if (design.Voxels.bIsInside(lo + new Vector3(((float)k + 0.5f) * (float)h, ((float)j + 0.5f) * (float)h, ((float)z + 0.5f) * (float)h)))
					{
						occ[(z * ny + j) * nx + k] = 1;
					}
				}
			}
		});
		string text = geometryKernel.NewWorkFile("topofluido", ".npy");
		Npy.WriteU8(text, occ, num, ny, nx);
		string text2 = geometryKernel.NewWorkFile("topofluido", ".npy");
		string value2 = geometryKernel.NewWorkFile("topofluido-vivo", ".npy");
		NodeProgress current = NodeProgress.Current;
		if (current != null)
		{
			TopologyNode.LiveGrid[current.Node] = (lo, (float)h);
			current.Report("Preparando la rejilla", 0.0);
		}
		List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
		foreach (StudyCondition condition in st.Conditions)
		{
			Dictionary<string, object> dictionary = new Dictionary<string, object>
			{
				["id"] = condition.Id,
				["name"] = condition.Name,
				["kind"] = condition.Kind,
				["value"] = condition.Value,
				["value2"] = condition.Value2,
				["dir"] = condition.Dir
			};
			if (condition.NeedsFaces)
			{
				dictionary["tris"] = SimNode.SurfaceFile(ctx, st.Selected[condition.Id]);
			}
			list.Add(dictionary);
		}
		JsonElement jsonElement = Engine.Shared.Call("fluidopt.optimize", new Dictionary<string, object>
		{
			["grid"] = text,
			["origin"] = new float[3] { lo.X, lo.Y, lo.Z },
			["h"] = h,
			["conditions"] = list,
			["fluid_rho"] = D("fl_rho"),
			["fluid_mu"] = D("fl_mu"),
			["fluid_cp"] = D("fl_cp"),
			["fluid_k"] = D("fl_k"),
			["solid_k"] = st.K,
			["objective"] = value,
			["volume_fraction"] = i.P("volume") / 100.0,
			["pressure_limit"] = i.P("pressure_limit"),
			["min_member"] = ((i.P("min_member") > 0.0) ? i.P("min_member") : (3.0 * h)),
			["overhang"] = i.P("overhang") >= 0.5,
			["build"] = i.T("build"),
			["symmetry"] = (from ch in i.T("symmetry")
				select ch.ToString()).ToArray(),
			["iterations"] = (int)i.P("iterations"),
			["out"] = text2,
			["live"] = value2
		});
		(float[] data, int[] shape) tuple = Npy.ReadF4(text2);
		float[] item = tuple.data;
		int[] item2 = tuple.shape;
		DensityField field = new DensityField(item, item2[2], item2[1], item2[0], lo, (float)h);
		float thr = (float)i.P("threshold");
		Voxels voxels;
		using (Trace.Lib("EVEREST", "canales lisos desde la densidad"))
		{
			voxels = ParallelImplicit.Intersect(design.Voxels, (Vector3 p) => (thr - field.At(p)) * (float)h * 2.2f);
		}
		Voxels voxels2 = design.Voxels.PkSubtract(voxels);
		NodeOutputs nodeOutputs = new NodeOutputs();
		Solid solid = new Solid(voxels2);
		Solid solid2 = new Solid(voxels);
		nodeOutputs.Values["out"] = solid;
		nodeOutputs.Values["fluid"] = solid2;
		nodeOutputs.Metrics["volume_mm3"] = Math.Round(solid.VolumeMm3, 1);
		nodeOutputs.Metrics["size_x_mm"] = Math.Round(solid.Max.X - solid.Min.X, 2);
		nodeOutputs.Metrics["size_y_mm"] = Math.Round(solid.Max.Y - solid.Min.Y, 2);
		nodeOutputs.Metrics["size_z_mm"] = Math.Round(solid.Max.Z - solid.Min.Z, 2);
		nodeOutputs.Metrics["fluid_volume_mm3"] = Math.Round(solid2.VolumeMm3, 1);
		nodeOutputs.Metrics["fluid_pct"] = Math.Round(100.0 * jsonElement.GetProperty("fluid_fraction").GetDouble(), 2);
		nodeOutputs.Metrics["pressure_drop_pa"] = Math.Round(jsonElement.GetProperty("pressure_drop_pa").GetDouble(), 4);
		nodeOutputs.Metrics["initial_pressure_drop_pa"] = Math.Round(jsonElement.GetProperty("initial_pressure_drop_pa").GetDouble(), 4);
		nodeOutputs.Metrics["iterations"] = jsonElement.GetProperty("iterations").GetInt32();
		nodeOutputs.Metrics["grid_cells"] = jsonElement.GetProperty("cells").GetInt32();
		nodeOutputs.Metrics["cell_mm"] = Math.Round(h, 3);
		nodeOutputs.Metrics["grayness_pct"] = Math.Round(100.0 * jsonElement.GetProperty("grayness").GetDouble(), 2);
		nodeOutputs.Metrics["opt_seconds"] = Math.Round(jsonElement.GetProperty("seconds").GetDouble(), 1);
		if (jsonElement.TryGetProperty("mean_heated_temperature_c", out var value3))
		{
			nodeOutputs.Metrics["mean_heated_temperature_c"] = Math.Round(value3.GetDouble(), 3);
		}
		if (jsonElement.TryGetProperty("max_temperature_c", out var value4))
		{
			nodeOutputs.Metrics["max_temperature_c"] = Math.Round(value4.GetDouble(), 3);
		}
		return nodeOutputs;
		double D(string k)
		{
			if (!st.Extra.TryGetValue(k, out object value5))
			{
				return 0.0;
			}
			return Convert.ToDouble(value5);
		}
	}
}
