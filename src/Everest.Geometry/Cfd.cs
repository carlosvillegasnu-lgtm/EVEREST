using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Everest.Core;
using PicoGK;

namespace Everest.Geometry;

public static class Cfd
{
	public sealed record CfdGrid(string Fluid, string? Solid, Vector3 Origin, double H, int FluidCells, int SolidCells);

	public static readonly ParamOption[] Fluids = new ParamOption[6]
	{
		new ParamOption("agua", "Agua (20 °C)"),
		new ParamOption("aire", "Aire (20 °C)"),
		new ParamOption("aceite", "Aceite ISO VG 32 (40 °C)"),
		new ParamOption("queroseno", "Queroseno / RP-1 (20 °C)"),
		new ParamOption("etanol", "Etanol (20 °C)"),
		new ParamOption("personalizado", "Personalizado")
	};

	public static bool IsCfd(string type)
	{
		return type.StartsWith("cfd_");
	}

	public static (double rho, double mu, double cp, double k) Props(string fluid)
	{
		(double, double, int, double) tuple = fluid switch
		{
			"aire" => (1.204, 1.81E-05, 1006, 0.0257), 
			"aceite" => (860.0, 0.0275, 1900, 0.13), 
			"queroseno" => (810.0, 0.0016, 2010, 0.13), 
			"etanol" => (789.0, 0.0012, 2440, 0.17), 
			_ => (998.0, 0.001, 4182, 0.6), 
		};
		return (rho: tuple.Item1, mu: tuple.Item2, cp: tuple.Item3, k: tuple.Item4);
	}

	public static List<string> Check(string type, List<StudyCondition> conds, bool hasSolid)
	{
		List<string> list = new List<string>();
		foreach (StudyCondition item in conds.Where((StudyCondition c) => c.NeedsFaces && c.Seeds.Count == 0 && c.Faces.Count == 0))
		{
			list.Add("«" + item.Name + "» no tiene caras: selecciónala en el panel y haz clic en la pieza.");
		}
		if (!conds.Any((StudyCondition c) => c.Kind == "entrada"))
		{
			list.Add("Falta una entrada: elige la tapa por donde entra el fluido.");
		}
		if (!conds.Any((StudyCondition c) => c.Kind == "salida"))
		{
			list.Add("Falta una salida: elige la tapa por donde sale (fija su presión).");
		}
		if (type == "cfd_conjugado")
		{
			if (!hasSolid && conds.Any((StudyCondition c) => c.Kind == "calor_volumen"))
			{
				list.Add("«Calor generado» necesita el sólido: conecta la pieza a la entrada «Sólido».");
			}
			if (!conds.Any((StudyCondition c) =>
			{
				switch (c.Kind)
				{
				case "flujo":
				case "calor_volumen":
				case "temperatura":
				case "conveccion":
					return true;
				default:
					return false;
				}
			}))
			{
				list.Add("Falta el calor: «Calor entrante» en una cara, «Calor generado» o una temperatura.");
			}
		}
		foreach (StudyCondition item2 in conds.Where((StudyCondition c) => c.Kind == "entrada" && c.Value <= 0.0))
		{
			list.Add("«" + item2.Name + "» tiene velocidad o caudal nulo.");
		}
		return list;
	}

	public static TriSurface PickSurface(object part, Solid? solid)
	{
		if (solid == null)
		{
			return StudyNode.SurfaceOf(part);
		}
		Voxels voxels = new Voxels(((part as Solid) ?? throw new ArgumentException("El estudio CFD necesita el fluido como sólido de vóxeles")).Voxels);
		voxels.PkAdd(solid.Voxels);
		return SurfaceTools.Of(new Solid(voxels));
	}

	public static CfdGrid Grid(GeometryKernel kernel, Solid fluid, Solid? solid, double h, int cells)
	{
		Vector3 lo = fluid.Min;
		Vector3 vector = fluid.Max;
		if (solid != null)
		{
			lo = Vector3.Min(lo, solid.Min);
			vector = Vector3.Max(vector, solid.Max);
		}
		if (h <= 0.0)
		{
			h = Math.Cbrt(fluid.VolumeMm3 / (double)Math.Max(1000, cells));
		}
		lo -= new Vector3((float)h);
		vector += new Vector3((float)h);
		Vector3 vector2 = vector - lo;
		int nx = (int)Math.Ceiling((double)vector2.X / h);
		int ny = (int)Math.Ceiling((double)vector2.Y / h);
		int num = (int)Math.Ceiling((double)vector2.Z / h);
		if ((long)nx * (long)ny * num > 60000000)
		{
			throw new ArgumentException("Rejilla CFD demasiado grande: aumenta el tamaño de celda");
		}
		byte[] f = new byte[nx * ny * num];
		byte[] s = ((solid == null) ? null : new byte[nx * ny * num]);
		int nf = 0;
		int ns = 0;
		Parallel.For(0, num, (int z) =>
		{
			int num2 = 0;
			int num3 = 0;
			for (int i = 0; i < ny; i++)
			{
				for (int j = 0; j < nx; j++)
				{
					Vector3 vecTestPoint = lo + new Vector3(((float)j + 0.5f) * (float)h, ((float)i + 0.5f) * (float)h, ((float)z + 0.5f) * (float)h);
					int num4 = (z * ny + i) * nx + j;
					if (fluid.Voxels.bIsInside(vecTestPoint))
					{
						f[num4] = 1;
						num2++;
					}
					else if (s != null && solid.Voxels.bIsInside(vecTestPoint))
					{
						s[num4] = 1;
						num3++;
					}
				}
			}
			Interlocked.Add(ref nf, num2);
			Interlocked.Add(ref ns, num3);
		});
		if (nf == 0)
		{
			throw new ArgumentException("El fluido no ocupa ninguna celda: reduce el tamaño de celda");
		}
		string text = kernel.NewWorkFile("cfd", ".npy");
		Npy.WriteU8(text, f, num, ny, nx);
		string text2 = null;
		if (s != null)
		{
			text2 = kernel.NewWorkFile("cfd", ".npy");
			Npy.WriteU8(text2, s, num, ny, nx);
		}
		return new CfdGrid(text, text2, lo, h, nf, ns);
	}

	public static NodeOutputs Solve(EvalContext ctx, StudySetup st, object part, Solid? solid, List<Dictionary<string, object>> conds, string field, string vtu, GeometryKernel kernel)
	{
		Solid solid2 = Prep.AsSolid(ctx, part);
		Dictionary<string, object> x = st.Extra;
		CfdGrid cfdGrid = Grid(kernel, solid2, (st.Type == "cfd_conjugado") ? solid : null, st.H, (int)D("cfd_cells"));
		bool flag = st.Type == "cfd_turbulento" || (x.TryGetValue("cfd_engine", out object value) && (string)value == "openfoam");
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		dictionary["fluid"] = cfdGrid.Fluid;
		dictionary["origin"] = new float[3]
		{
			cfdGrid.Origin.X,
			cfdGrid.Origin.Y,
			cfdGrid.Origin.Z
		};
		dictionary["h"] = cfdGrid.H;
		dictionary["fluid_rho"] = D("fl_rho");
		dictionary["fluid_mu"] = D("fl_mu");
		dictionary["fluid_cp"] = D("fl_cp");
		dictionary["fluid_k"] = D("fl_k");
		dictionary["conditions"] = conds;
		dictionary["energy"] = st.Type == "cfd_conjugado";
		dictionary["solid_k"] = st.K;
		dictionary["iterations"] = (int)D("cfd_iter");
		dictionary["vtu"] = vtu;
		dictionary["field"] = field;
		dictionary["turbulence"] = ((st.Type == "cfd_turbulento") ? "kOmegaSST" : "laminar");
		Dictionary<string, object> dictionary2 = dictionary;
		if (cfdGrid.Solid != null)
		{
			dictionary2["solid"] = cfdGrid.Solid;
		}
		if (flag)
		{
			string text = kernel.NewWorkFile("cfd", ".stl");
			using (Mesh mesh = solid2.Voxels.PkMesh())
			{
				mesh.SaveToStlFile(text);
			}
			dictionary2["stl"] = text;
			dictionary2["work"] = kernel.NewWorkFile("openfoam", "");
			dictionary2["min_mm"] = new float[3]
			{
				solid2.Min.X,
				solid2.Min.Y,
				solid2.Min.Z
			};
			dictionary2["max_mm"] = new float[3]
			{
				solid2.Max.X,
				solid2.Max.Y,
				solid2.Max.Z
			};
		}
		JsonElement e = Engine.Shared.Call(flag ? "cfd.openfoam" : "cfd.study", dictionary2);
		NodeOutputs o = new NodeOutputs();
		o.Values["field"] = new SimField(field)
		{
			VtuPath = vtu
		};
		o.Values["report"] = new StudyReport(st.Type, e.GetRawText());
		Put("pressure_drop_pa", N(e, "pressure_drop_pa"), 3);
		Put("flow_in_l_min", N(e, "flow_in_l_min"), 5);
		Put("max_velocity_m_s", N(e, "max_velocity_m_s"), 5);
		double num = 0.0;
		foreach (JsonElement item in e.GetProperty("inlets").EnumerateArray())
		{
			num = Math.Max(num, N(item, "reynolds"));
		}
		Put("reynolds", num, 1);
		foreach (JsonElement item2 in e.GetProperty("outlets").EnumerateArray())
		{
			Put("flow_l_min@" + item2.GetProperty("name").GetString(), N(item2, "flow_l_min"), 5);
		}
		if (e.TryGetProperty("energy", out var value2) && value2.ValueKind == JsonValueKind.Object && value2.EnumerateObject().Any())
		{
			Put("max_temperature_c", N(value2, "max_temperature_c"), 3);
			Put("max_solid_temperature_c", N(value2, "max_solid_temperature_c"), 3);
			Put("outlet_temperature_c", N(value2, "outlet_temperature_c"), 3);
			Put("heat_balance_pct", N(value2, "balance_pct"), 3);
		}
		JsonElement property = e.GetProperty("solver_card");
		Put("elements", N(property, "elements"), 0);
		Put("dofs", N(property, "dofs"), 0);
		Put("mass_balance_pct", N(property, "mass_balance_pct"), 4);
		return o;
		double D(string k)
		{
			if (!x.TryGetValue(k, out object value3))
			{
				return 0.0;
			}
			return Convert.ToDouble(value3);
		}
		static double N(JsonElement jsonElement, string n)
		{
			if (!jsonElement.TryGetProperty(n, out var value3) || value3.ValueKind != JsonValueKind.Number)
			{
				return double.NaN;
			}
			return value3.GetDouble();
		}
		void Put(string k, double v, int d)
		{
			if (!double.IsNaN(v))
			{
				o.Metrics[k] = Math.Round(v, d);
			}
		}
	}
}
