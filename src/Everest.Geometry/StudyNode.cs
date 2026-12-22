using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Everest.Core;

namespace Everest.Geometry;

public sealed class StudyNode : SimNode
{
	public static readonly ParamOption[] Types = new ParamOption[11]
	{
		new ParamOption("estatica", "Estática lineal"),
		new ParamOption("modal", "Frecuencias (modal)"),
		new ParamOption("armonica", "Respuesta armónica"),
		new ParamOption("aleatoria", "Vibración aleatoria (PSD)"),
		new ParamOption("pandeo", "Pandeo lineal"),
		new ParamOption("termica", "Térmica estacionaria"),
		new ParamOption("transitoria", "Térmica transitoria"),
		new ParamOption("termomecanica", "Termomecánica"),
		new ParamOption("cfd_laminar", "CFD laminar"),
		new ParamOption("cfd_turbulento", "CFD turbulento (OpenFOAM k-ω SST)"),
		new ParamOption("cfd_conjugado", "CFD con calor (conjugado)")
	};

	private static readonly string[] SignedTexts = new string[6] { "type", "conditions", "cases", "psd", "fluid", "cfd_engine" };

	public override string Id => "sim.study";

	public override string Label => "Estudio";

	public override string Description => "Simulación sobre la pieza: elige el tipo, pon apoyos y cargas con clic en el visor, agrúpalos en casos de carga y resuelve. Guarda la ficha del solver con cada resultado.";

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[32];
			IReadOnlyList<ParamOption> types = Types;
			array[0] = new ParamDef("type", "Tipo de estudio", ParamKind.Text, 0.0, null, null, null, "estatica", types);
			array[1] = new ParamDef("conditions", "Condiciones", ParamKind.Text, 0.0, null, null, "Se editan en el panel del estudio", "[]");
			array[2] = new ParamDef("cases", "Casos de carga", ParamKind.Text, 0.0, null, null, "Se editan en el panel del estudio", "[]");
			array[3] = new ParamDef("auto", "Resolver automáticamente", ParamKind.Bool, 0.0, null, null, "Sí: recalcula con cada cambio. No: solo al pulsar «Resolver» (recomendado al preparar el estudio)");
			array[4] = new ParamDef("solved", "Firma resuelta", ParamKind.Text, 0.0, null, null, "Interno: qué preparación se resolvió por última vez", "");
			array[5] = SimNode.MeshSize;
			array[6] = SimNode.EOverride;
			array[7] = SimNode.NuOverride;
			array[8] = new ParamDef("yield", "Límite elástico", ParamKind.Number, 0.0, 0.0, null, "MPa. 0 = el del material");
			array[9] = new ParamDef("rho", "Densidad", ParamKind.Number, 0.0, 0.0, null, "g/cm³. 0 = la del material");
			array[10] = new ParamDef("modes", "Número de modos", ParamKind.Integer, 6.0, 1.0, 30.0);
			array[11] = new ParamDef("convergence", "Comprobar convergencia de malla", ParamKind.Bool, 0.0, null, null, "Resuelve otra vez con elementos 1,5 veces más pequeños y compara");
			array[12] = new ParamDef("f_min", "Frecuencia inicial", ParamKind.Number, 10.0, 0.1, null, "Hz, respuesta armónica");
			array[13] = new ParamDef("f_max", "Frecuencia final", ParamKind.Number, 2000.0, 1.0, null, "Hz, respuesta armónica");
			array[14] = new ParamDef("n_freq", "Puntos del barrido", ParamKind.Integer, 200.0, 20.0, 2000.0);
			array[15] = new ParamDef("damping", "Amortiguamiento", ParamKind.Number, 2.0, 0.01, 50.0, "% del crítico, igual para todos los modos (2 % es típico en metal atornillado; 0,5–1 % en una pieza monolítica)");
			array[16] = new ParamDef("psd", "PSD de entrada", ParamKind.Text, 0.0, null, null, "Pares «Hz g²/Hz» separados por «;». Entre puntos, rectas en escala log-log como en las especificaciones de lanzador", "20 0.0044; 100 0.0044; 300 0.01; 700 0.01; 2000 0.0026");
			array[17] = new ParamDef("k", "Conductividad", ParamKind.Number, 0.0, 0.0, null, "W/(m·K). 0 = la del material");
			array[18] = new ParamDef("cp", "Calor específico", ParamKind.Number, 0.0, 0.0, null, "J/(kg·K). 0 = el del material");
			array[19] = new ParamDef("alpha", "Dilatación térmica", ParamKind.Number, 0.0, 0.0, null, "×10⁻⁶ /K. 0 = la del material");
			array[20] = new ParamDef("t_ref", "Temperatura sin tensiones", ParamKind.Number, 20.0, null, null, "°C, termomecánica");
			array[21] = new ParamDef("t_end", "Tiempo final", ParamKind.Number, 60.0, 0.001, null, "s, térmica transitoria");
			array[22] = new ParamDef("steps", "Pasos de tiempo", ParamKind.Integer, 60.0, 2.0, 2000.0);
			array[23] = new ParamDef("t0", "Temperatura inicial", ParamKind.Number, 20.0, null, null, "°C, térmica transitoria");
			types = Cfd.Fluids;
			array[24] = new ParamDef("fluid", "Fluido", ParamKind.Text, 0.0, null, null, null, "agua", types);
			array[25] = new ParamDef("fl_rho", "Densidad del fluido", ParamKind.Number, 0.0, 0.0, null, "kg/m³. 0 = la del fluido elegido");
			array[26] = new ParamDef("fl_mu", "Viscosidad", ParamKind.Number, 0.0, 0.0, null, "Pa·s. 0 = la del fluido elegido");
			array[27] = new ParamDef("fl_cp", "Calor específico del fluido", ParamKind.Number, 0.0, 0.0, null, "J/(kg·K). 0 = el del fluido elegido");
			array[28] = new ParamDef("fl_k", "Conductividad del fluido", ParamKind.Number, 0.0, 0.0, null, "W/(m·K). 0 = la del fluido elegido");
			array[29] = new ParamDef("cfd_cells", "Celdas de fluido", ParamKind.Integer, 40000.0, 1000.0, 3000000.0, "Con tamaño de elemento 0, la celda se elige para tener unas tantas en el fluido");
			array[30] = new ParamDef("cfd_iter", "Iteraciones", ParamKind.Integer, 40.0, 1.0, 5000.0, "Picard (EVEREST) o SIMPLE (OpenFOAM)");
			types = Lista.De<ParamOption>(new ParamOption[2]
			{
				new ParamOption("everest", "EVEREST (laminar, sin instalar nada)"),
				new ParamOption("openfoam", "OpenFOAM (WSL o Linux)")
			});
			array[31] = new ParamDef("cfd_engine", "Solver de fluidos", ParamKind.Text, 0.0, null, null, null, "everest", types);
			return Lista.De<ParamDef>(array);
		}
	}

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef[3]
	{
		new PortDef("part", "Pieza", "part"),
		new PortDef("material", "Material de lattice", "material", Optional: true),
		new PortDef("solid", "Sólido (calor)", "solid", Optional: true)
	});

	public override IReadOnlyList<PortDef> Outputs => Lista.De<PortDef>(new PortDef[3]
	{
		new PortDef("field", "Resultados", "field"),
		new PortDef("study", "Estudio", "study"),
		new PortDef("report", "Informe", "report")
	});

	public static bool IsDynamic(string t)
	{
		if (t == "armonica" || t == "aleatoria")
		{
			return true;
		}
		return false;
	}

	public static bool IsThermalType(string t)
	{
		if (t == "termica" || t == "transitoria")
		{
			return true;
		}
		return false;
	}

	public string SignatureOf(NodeInstance n, object part, Solid? solid)
	{
		return Signature(SignedTexts.ToDictionary((string k) => k, (string k) => n.Texts?.GetValueOrDefault(k) ?? Params.First((ParamDef p) => p.Name == k).DefaultText ?? ""), Params.Where((ParamDef p) => p.Kind != ParamKind.Text).ToDictionary((ParamDef p) => p.Name, (ParamDef p) => (!n.Params.TryGetValue(p.Name, out var value)) ? p.Default : value), part, solid);
	}

	public static string Signature(IReadOnlyDictionary<string, string> texts, IReadOnlyDictionary<string, double> numbers, object part, Solid? solid)
	{
		StringBuilder stringBuilder = new StringBuilder();
		string[] signedTexts = SignedTexts;
		foreach (string text in signedTexts)
		{
			stringBuilder.Append(text).Append('=').Append(texts.GetValueOrDefault(text))
				.Append(';');
		}
		foreach (var (text3, num2) in numbers.OrderBy((KeyValuePair<string, double> x) => x.Key, StringComparer.Ordinal))
		{
			if (!(text3 == "auto"))
			{
				stringBuilder.Append(text3).Append('=').Append(num2.ToString("R", CultureInfo.InvariantCulture))
					.Append(';');
			}
		}
		StringBuilder stringBuilder2 = stringBuilder;
		string value;
		if (part is BrepShape brepShape)
		{
			value = FormattableString.Invariant($"brep:{brepShape.Min}{brepShape.Max}{brepShape.VolumeMm3:R}/{brepShape.Faces}");
		}
		else
		{
			value = ((!(part is Solid solid2)) ? "?" : FormattableString.Invariant($"vox:{solid2.Min}{solid2.Max}{solid2.VolumeMm3:R}"));
		}
		stringBuilder2.Append(value);
		if (solid != null)
		{
			stringBuilder.Append(FormattableString.Invariant($"solid:{solid.Min}{solid.Max}{solid.VolumeMm3:R}"));
		}
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stringBuilder.ToString()))).Substring(0, 12);
	}

	public static Dictionary<string, object> MeshFor(EvalContext ctx, object part, double h)
	{
		return SimNode.MeshSpec(ctx, part, h);
	}

	public static TriSurface SurfaceOf(object part)
	{
		if (!(part is BrepShape brepShape))
		{
			if (part is Solid s)
			{
				return SurfaceTools.Of(s);
			}
			throw new ArgumentException("Se esperaba una pieza");
		}
		return brepShape.Surface;
	}

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		object part = i.Port<object>("part");
		Dictionary<string, string> texts = SignedTexts.ToDictionary((string result) => result, i.T);
		Dictionary<string, double> numbers = Params.Where((ParamDef p) => p.Kind != ParamKind.Text).ToDictionary((ParamDef p) => p.Name, (ParamDef p) => i.P(p.Name));
		Solid solid = i.Opt<Solid>("solid");
		string text = Signature(texts, numbers, part, solid);
		List<StudyCondition> conds = StudyText.ParseConditions(i.T("conditions"));
		List<string> list = (Cfd.IsCfd(i.T("type")) ? Cfd.Check(i.T("type"), conds, solid != null) : Check(i.T("type"), conds, StudyText.ParseCases(i.T("cases"), conds)));
		if (list.Count > 0)
		{
			throw new PendingException(string.Join(" ", list));
		}
		if (i.P("auto") < 0.5 && i.T("solved") != text)
		{
			throw new PendingException("Preparado. Pulsa «Resolver» para calcular (o activa «Resolver automáticamente»).");
		}
		Material material = SimNode.Mat(ctx);
		string type = i.T("type");
		(double, double, double, double) tuple = Cfd.Props(i.T("fluid"));
		List<StudyCase> cases = StudyText.ParseCases(i.T("cases"), conds);
		TriSurface surf = (Cfd.IsCfd(type) ? Cfd.PickSurface(part, solid) : SurfaceOf(part));
		double e = ((i.P("E") > 0.0) ? i.P("E") : material.E);
		double nu = ((i.P("nu") > 0.0) ? i.P("nu") : material.Nu);
		double rho = ((i.P("rho") > 0.0) ? i.P("rho") : material.Density);
		double yield = ((i.P("yield") > 0.0) ? i.P("yield") : material.Yield);
		int modes = (int)i.P("modes");
		double h = i.P("h");
		double k = ((i.P("k") > 0.0) ? i.P("k") : material.K);
		double cp = ((i.P("cp") > 0.0) ? i.P("cp") : material.Cp);
		double alpha = ((i.P("alpha") > 0.0) ? i.P("alpha") : material.Alpha);
		Dictionary<string, object> dictionary = new Dictionary<string, object>
		{
			["f_min"] = i.P("f_min"),
			["f_max"] = i.P("f_max"),
			["n_freq"] = (int)i.P("n_freq"),
			["damping"] = i.P("damping") / 100.0,
			["psd"] = i.T("psd"),
			["t_ref"] = i.P("t_ref"),
			["t_end"] = i.P("t_end"),
			["steps"] = (int)i.P("steps"),
			["t0"] = i.P("t0")
		};
		double num;
		if (!(i.P("fl_rho") > 0.0))
		{
			(num, _, _, _) = tuple;
		}
		else
		{
			num = i.P("fl_rho");
		}
		dictionary["fl_rho"] = num;
		dictionary["fl_mu"] = ((i.P("fl_mu") > 0.0) ? i.P("fl_mu") : tuple.Item2);
		dictionary["fl_cp"] = ((i.P("fl_cp") > 0.0) ? i.P("fl_cp") : tuple.Item3);
		dictionary["fl_k"] = ((i.P("fl_k") > 0.0) ? i.P("fl_k") : tuple.Item4);
		dictionary["cfd_cells"] = (int)i.P("cfd_cells");
		dictionary["cfd_iter"] = (int)i.P("cfd_iter");
		dictionary["cfd_engine"] = i.T("cfd_engine");
		StudySetup studySetup = BuildSetup(type, conds, cases, surf, e, nu, rho, yield, modes, h, k, cp, alpha, dictionary);
		if (Cfd.IsCfd(type))
		{
			studySetup.Solid = solid;
		}
		NodeOutputs nodeOutputs = Solve(ctx, studySetup, part, i.P("convergence") >= 0.5, i.Opt<LatticeMaterial>("material"));
		nodeOutputs.Values["study"] = studySetup;
		return nodeOutputs;
	}

	public static List<string> Check(string type, List<StudyCondition> conds, List<StudyCase> cases)
	{
		List<string> list = new List<string>();
		foreach (StudyCondition item in conds.Where((StudyCondition c) => c.NeedsFaces && c.Seeds.Count == 0 && c.Faces.Count == 0))
		{
			list.Add("«" + item.Name + "» no tiene caras: selecciónala en el panel y haz clic en la pieza.");
		}
		if (type == "modal")
		{
			return list;
		}
		if (IsThermalType(type) || type == "termomecanica")
		{
			if (!conds.Any((StudyCondition c) => c.IsThermalAnchor))
			{
				list.Add("Falta una temperatura fija o una convección: sin ellas la temperatura no queda definida.");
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
				list.Add("Falta una condición térmica.");
			}
			if (type == "termomecanica" && !conds.Any((StudyCondition c) => c.IsSupport))
			{
				list.Add("Falta un apoyo (deslizante basta) para que la pieza pueda dilatarse sin moverse libre.");
			}
			return list;
		}
		if (type == "aleatoria")
		{
			if (!conds.Any((StudyCondition c) => c.IsSupport))
			{
				list.Add("Falta un apoyo: es la base que vibra.");
			}
			if (!conds.Any((StudyCondition c) => c.Kind == "gravedad"))
			{
				list.Add("Añade una «Gravedad / aceleración»: su dirección es la de la vibración (el valor no cuenta, manda la PSD).");
			}
			return list;
		}
		if (conds.Count == 0)
		{
			list.Add("Añade al menos un apoyo y una carga: elige el tipo de condición y haz clic en las caras de la pieza.");
			return list;
		}
		if (!conds.Any((StudyCondition c) => c.IsSupport))
		{
			list.Add("Falta un apoyo: sin él la pieza se movería libremente.");
		}
		if (!conds.Any((StudyCondition c) => c.IsLoad))
		{
			list.Add("Falta una carga (fuerza, presión o gravedad).");
		}
		foreach (StudyCondition item2 in conds.Where((StudyCondition c) => c.Kind == "fuerza" && ((!(c.Dir == "normal")) ? (c.Vector == Vector3.Zero) : (c.Value == 0.0))))
		{
			list.Add("«" + item2.Name + "» vale 0 N.");
		}
		foreach (StudyCase item3 in cases.Where((StudyCase c) => !c.Conditions.Any((string id) => conds.Any((StudyCondition x) => x.Id == id && x.IsLoad))))
		{
			list.Add("El caso «" + item3.Name + "» no tiene cargas.");
		}
		foreach (StudyCase item4 in cases.Where((StudyCase c) => !c.Conditions.Any((string id) => conds.Any((StudyCondition x) => x.Id == id && x.IsSupport))))
		{
			list.Add("El caso «" + item4.Name + "» no tiene apoyos.");
		}
		return list;
	}

	public static StudySetup BuildSetup(string type, List<StudyCondition> conds, List<StudyCase> cases, TriSurface surf, double E, double nu, double rho, double yield, int modes, double h, double k = 0.0, double cp = 0.0, double alpha = 0.0, Dictionary<string, object>? extra = null)
	{
		if (E <= 0.0 && !Cfd.IsCfd(type))
		{
			throw new ArgumentException("El material no tiene módulo de Young: indícalo en el estudio");
		}
		Dictionary<string, TriSurface> dictionary = new Dictionary<string, TriSurface>();
		foreach (StudyCondition item in conds.Where((StudyCondition c) => c.NeedsFaces))
		{
			bool[] array = StudyText.Select(surf, item);
			if (!array.Any((bool x) => x))
			{
				throw new ArgumentException("«" + item.Name + "» no coincide con ninguna cara de la pieza: vuelve a elegirla");
			}
			dictionary[item.Id] = surf.WithSelection(array);
		}
		if ((IsThermalType(type) || type == "termomecanica" || type == "cfd_conjugado") && k <= 0.0)
		{
			throw new ArgumentException("El material no tiene conductividad térmica: indícala en el estudio");
		}
		if (type == "transitoria" && cp <= 0.0)
		{
			throw new ArgumentException("El material no tiene calor específico: indícalo en el estudio");
		}
		if (type == "termomecanica" && alpha <= 0.0)
		{
			throw new ArgumentException("El material no tiene coeficiente de dilatación: indícalo en el estudio");
		}
		return new StudySetup
		{
			Type = type,
			Conditions = conds,
			Cases = cases,
			Selected = dictionary,
			E = E,
			Nu = nu,
			Rho = rho,
			Yield = yield,
			Modes = modes,
			H = h,
			K = k,
			Cp = cp,
			Alpha = alpha,
			Extra = (extra ?? new Dictionary<string, object>())
		};
	}

	public static NodeOutputs Solve(EvalContext ctx, StudySetup s, object part, bool convergence, LatticeMaterial? material = null, double hOverride = 0.0)
	{
		(string field, string vtu) tuple = SimNode.OutFiles(ctx);
		string item = tuple.field;
		string item2 = tuple.vtu;
		List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
		foreach (StudyCondition condition in s.Conditions)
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
				TriSurface triSurface = s.Selected[condition.Id];
				dictionary["tris"] = SimNode.SurfaceFile(ctx, triSurface);
				Vector3 vector = StudyText.Force(condition, triSurface, triSurface.Selected);
				dictionary["vector"] = new double[3] { vector.X, vector.Y, vector.Z };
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
		if (Cfd.IsCfd(s.Type))
		{
			return Cfd.Solve(ctx, s, part, s.Solid, list, item, item2, SimNode.Kernel(ctx));
		}
		Dictionary<string, object> dictionary2 = new Dictionary<string, object>
		{
			["mesh"] = SimNode.MeshSpec(ctx, part, (hOverride > 0.0) ? hOverride : s.H),
			["E"] = s.E,
			["nu"] = s.Nu,
			["rho"] = s.Rho * 1E-09,
			["yield"] = s.Yield,
			["conditions"] = list,
			["cases"] = s.Cases.Select((StudyCase c) => new Dictionary<string, object>
			{
				["name"] = c.Name,
				["weight"] = c.Weight,
				["conditions"] = c.Conditions
			}).ToList(),
			["modes"] = s.Modes,
			["convergence"] = convergence,
			["vtu"] = item2,
			["field"] = item,
			["k"] = s.K / 1000.0,
			["rho_cp"] = s.Rho * 1E-06 * s.Cp,
			["alpha"] = s.Alpha * 1E-06
		};
		foreach (var (key, value) in s.Extra)
		{
			dictionary2[key] = value;
		}
		if (s.Type == "transitoria")
		{
			dictionary2["transient"] = true;
		}
		if ((object)material != null)
		{
			dictionary2["material_field"] = new Dictionary<string, object>
			{
				["npy"] = material.Path,
				["origin"] = new float[3]
				{
					material.Origin.X,
					material.Origin.Y,
					material.Origin.Z
				},
				["h"] = material.H
			};
		}
		string text2;
		switch (s.Type)
		{
		case "modal":
			text2 = "study.modal";
			break;
		case "armonica":
			text2 = "physics.harmonic";
			break;
		case "aleatoria":
			text2 = "physics.random";
			break;
		case "pandeo":
			text2 = "physics.buckling";
			break;
		case "termica":
		case "transitoria":
			text2 = "physics.thermal";
			break;
		case "termomecanica":
			text2 = "physics.thermomechanical";
			break;
		default:
			text2 = "study.static";
			break;
		}
		string cmd = text2;
		JsonElement r = Engine.Shared.Call(cmd, dictionary2);
		NodeOutputs o = new NodeOutputs();
		o.Values["field"] = new SimField(item)
		{
			VtuPath = item2
		};
		o.Values["report"] = new StudyReport(s.Type, r.GetRawText());
		switch (s.Type)
		{
		case "armonica":
		{
			JsonElement property2 = r.GetProperty("peak");
			Put("peak_freq_hz", D(property2, "frequency_hz"), 2);
			Put("max_displacement_mm", D(property2, "max_displacement_mm"), 5);
			Put("max_von_mises_mpa", D(property2, "max_von_mises_mpa"), 2);
			Put("safety_factor", D(property2, "safety_factor"), 3);
			Modes();
			Card();
			return o;
		}
		case "aleatoria":
			Put("grms_input", D(r, "grms"), 3);
			Put("rms_displacement_mm", D(r, "rms_displacement_mm"), 5);
			Put("rms_von_mises_mpa", D(r, "rms_von_mises_mpa"), 2);
			Put("von_mises_3sigma_mpa", D(r, "von_mises_3sigma_mpa"), 2);
			Put("safety_factor_3sigma", D(r, "safety_factor_3sigma"), 3);
			Modes();
			Card();
			return o;
		case "pandeo":
		{
			foreach (JsonElement item3 in r.GetProperty("modes").EnumerateArray())
			{
				o.Metrics[$"buckling_factor_{item3.GetProperty("mode").GetInt32()}"] = Math.Round(item3.GetProperty("load_factor").GetDouble(), 4);
			}
			JsonElement e = r.GetProperty("modes").EnumerateArray().First();
			Put("critical_load_n", D(e, "critical_load_n"), 2);
			Put("applied_force_n", D(r, "applied_force_n"), 3);
			Card();
			return o;
		}
		case "termica":
		case "transitoria":
		{
			Put("max_temperature_c", D(r, "max_temperature_c"), 3);
			Put("min_temperature_c", D(r, "min_temperature_c"), 3);
			if (r.TryGetProperty("heat_in_w", out var value4) && value4.ValueKind == JsonValueKind.Object)
			{
				foreach (JsonProperty item4 in value4.EnumerateObject())
				{
					o.Metrics["heat_w@" + item4.Name] = Math.Round(item4.Value.GetDouble(), 4);
				}
			}
			Card();
			return o;
		}
		case "termomecanica":
		{
			JsonElement e2 = r.GetProperty("cases").EnumerateArray().First();
			Put("max_temperature_c", D(r, "max_temperature_c"), 3);
			Put("min_temperature_c", D(r, "min_temperature_c"), 3);
			Put("max_von_mises_mpa", D(e2, "max_von_mises_mpa"), 2);
			Put("max_displacement_mm", D(e2, "max_displacement_mm"), 5);
			Put("safety_factor", D(e2, "safety_factor"), 3);
			Card();
			return o;
		}
		default:
		{
			JsonElement property = r.GetProperty("solver_card");
			o.Metrics["elements"] = property.GetProperty("elements").GetInt32();
			o.Metrics["dofs"] = property.GetProperty("dofs").GetInt32();
			o.Metrics["mesh_quality_min"] = Math.Round(property.GetProperty("quality_min").GetDouble(), 3);
			if (s.Type == "modal")
			{
				foreach (JsonElement item5 in r.GetProperty("modes").EnumerateArray())
				{
					int @int = item5.GetProperty("mode").GetInt32();
					o.Metrics[$"freq_{@int}_hz"] = Math.Round(item5.GetProperty("frequency_hz").GetDouble(), 2);
				}
				if (property.TryGetProperty("mass_kg", out var value2))
				{
					o.Metrics["mass_g"] = Math.Round(value2.GetDouble() * 1000.0, 2);
				}
				return o;
			}
			double num = 0.0;
			double num2 = 0.0;
			double num3 = 0.0;
			double num4 = 0.0;
			double num5 = double.MaxValue;
			double num6 = 0.0;
			foreach (JsonElement item6 in r.GetProperty("cases").EnumerateArray())
			{
				num = Math.Max(num, item6.GetProperty("max_von_mises_mpa").GetDouble());
				num2 = Math.Max(num2, item6.GetProperty("max_displacement_mm").GetDouble());
				num3 = Math.Max(num3, item6.GetProperty("max_von_mises_gauss_mpa").GetDouble());
				num4 = Math.Max(num4, item6.GetProperty("reaction_error_pct").GetDouble());
				num6 = Math.Max(num6, item6.GetProperty("applied_force_n").GetDouble());
				if (item6.GetProperty("safety_factor").ValueKind == JsonValueKind.Number)
				{
					num5 = Math.Min(num5, item6.GetProperty("safety_factor").GetDouble());
				}
			}
			o.Metrics["max_von_mises_mpa"] = Math.Round(num, 2);
			o.Metrics["max_displacement_mm"] = Math.Round(num2, 5);
			o.Metrics["max_von_mises_gauss_mpa"] = Math.Round(num3, 2);
			o.Metrics["reaction_error_pct"] = Math.Round(num4, 4);
			o.Metrics["applied_force_n"] = Math.Round(num6, 4);
			o.Metrics["load_cases"] = s.Cases.Count;
			if (num5 < double.MaxValue)
			{
				o.Metrics["safety_factor"] = Math.Round(num5, 3);
			}
			if (r.TryGetProperty("convergence", out var value3))
			{
				o.Metrics["mesh_change_pct"] = Math.Round(value3.GetProperty("cases").EnumerateArray().Max((JsonElement x) => Math.Max(x.GetProperty("displacement_change_pct").GetDouble(), x.GetProperty("stress_change_pct").GetDouble())), 2);
			}
			return o;
		}
		}
		void Card()
		{
			JsonElement property3 = r.GetProperty("solver_card");
			o.Metrics["elements"] = property3.GetProperty("elements").GetInt32();
			o.Metrics["dofs"] = property3.GetProperty("dofs").GetInt32();
		}
		static double D(JsonElement jsonElement, string n)
		{
			if (!jsonElement.TryGetProperty(n, out var value5) || value5.ValueKind != JsonValueKind.Number)
			{
				return double.NaN;
			}
			return value5.GetDouble();
		}
		void Modes()
		{
			if (!r.TryGetProperty("modes", out var value5))
			{
				return;
			}
			foreach (JsonElement item7 in value5.EnumerateArray())
			{
				if (item7.TryGetProperty("frequency_hz", out var value6))
				{
					o.Metrics[$"freq_{item7.GetProperty("mode").GetInt32()}_hz"] = Math.Round(value6.GetDouble(), 2);
				}
			}
		}
		void Put(string name, double v, int digits)
		{
			if (!double.IsNaN(v))
			{
				o.Metrics[name] = Math.Round(v, digits);
			}
		}
	}
}
