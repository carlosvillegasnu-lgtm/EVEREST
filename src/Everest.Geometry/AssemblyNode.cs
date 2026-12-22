using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Everest.Core;

namespace Everest.Geometry;

public sealed class AssemblyNode : SimNode
{
	private static readonly ParamOption[] Contacts = new ParamOption[3]
	{
		new ParamOption("rozamiento", "Con rozamiento"),
		new ParamOption("sin", "Sin rozamiento"),
		new ParamOption("pegado", "Pegado (soldado o adherido)")
	};

	private static readonly ParamOption[] Sizes;

	private static readonly ParamOption[] Classes;

	private static readonly ParamOption[] Ends;

	public override string Id => "sim.assembly";

	public override string Label => "Conjunto atornillado";

	public override string Description => "Varias piezas que se tocan, con contacto, rozamiento y tornillos con pretensado.";

	private static IReadOnlyList<ParamOption> MaterialOptions
	{
		get
		{
			List<ParamOption> list = new List<ParamOption>();
			list.Add(new ParamOption("proyecto", "El del proyecto"));
			list.AddRange(Materials.All.Select((Material m) => new ParamOption(m.Id, m.Name)));
			return Lista.De<ParamOption>(list);
		}
	}

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[16];
			IReadOnlyList<ParamOption> ends = Ends;
			array[0] = new ParamDef("bolts", "Tornillos", ParamKind.Text, 0.0, null, null, null, "tuerca", ends);
			ends = Sizes;
			array[1] = new ParamDef("size", "Métrica", ParamKind.Text, 0.0, null, null, null, "auto", ends);
			ends = Classes;
			array[2] = new ParamDef("grade", "Clase", ParamKind.Text, 0.0, null, null, null, "8.8", ends);
			array[3] = new ParamDef("preload", "Precarga", ParamKind.Number, 0.0, 0.0, 5000000.0);
			ends = Contacts;
			array[4] = new ParamDef("contact", "Contacto", ParamKind.Text, 0.0, null, null, null, "rozamiento", ends);
			array[5] = new ParamDef("mu", "Rozamiento", ParamKind.Number, 0.15, 0.0, 2.0);
			array[6] = new ParamDef("fx", "Fuerza X", ParamKind.Number, 0.0);
			array[7] = new ParamDef("fy", "Fuerza Y", ParamKind.Number, 0.0);
			array[8] = new ParamDef("fz", "Fuerza Z", ParamKind.Number, 1000.0);
			array[9] = new ParamDef("p", "Presión", ParamKind.Number, 0.0);
			ends = MaterialOptions;
			array[10] = new ParamDef("mat1", "Material de la pieza 1", ParamKind.Text, 0.0, null, null, null, "proyecto", ends);
			ends = MaterialOptions;
			array[11] = new ParamDef("mat2", "Material de la pieza 2", ParamKind.Text, 0.0, null, null, null, "proyecto", ends);
			ends = MaterialOptions;
			array[12] = new ParamDef("mat3", "Material de la pieza 3", ParamKind.Text, 0.0, null, null, null, "proyecto", ends);
			array[13] = SimNode.MeshSize;
			array[14] = new ParamDef("close", "Holgura que se cierra", ParamKind.Length, 0.05, 0.0, 1.0);
			array[15] = new ParamDef("dw", "Diámetro bajo la cabeza", ParamKind.Length, 0.0, 0.0, 100.0);
			return Lista.De<ParamDef>(array);
		}
	}

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef[5]
	{
		new PortDef("a", "Pieza 1", "brep"),
		new PortDef("b", "Pieza 2", "brep"),
		new PortDef("c", "Pieza 3", "brep", Optional: true),
		new PortDef("fixed", "Caras fijas", "surface"),
		new PortDef("load", "Caras cargadas", "surface")
	});

	private static double Proof(string c)
	{
		return c switch
		{
			"10.9" => 940, 
			"12.9" => 1100, 
			"a2-70" => 450, 
			"a4-80" => 600, 
			_ => 640, 
		};
	}

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
		List<Material> list2 = new List<Material>();
		(string, string)[] array = new (string, string)[3]
		{
			("a", "mat1"),
			("b", "mat2"),
			("c", "mat3")
		};
		bool flag;
		string text;
		for (int j = 0; j < array.Length; j++)
		{
			(string, string) tuple = array[j];
			string item = tuple.Item1;
			string item2 = tuple.Item2;
			BrepShape brepShape = i.Opt<BrepShape>(item);
			if (brepShape != null)
			{
				if (brepShape.Faces > 600)
				{
					throw new ArgumentException($"La pieza {list.Count + 1} tiene {brepShape.Faces} caras: el contacto necesita piezas de CAD sencillas (menos de 600 caras)");
				}
				text = i.T(item2);
				flag = (((text != null && text.Length == 0) || text == "proyecto") ? true : false);
				Material material = (flag ? SimNode.Mat(ctx) : Materials.Get(i.T(item2)));
				if (material.E <= 0.0)
				{
					throw new ArgumentException("El material «" + material.Name + "» no tiene módulo de Young");
				}
				double num = Vector3.Distance(brepShape.Min, brepShape.Max);
				list.Add(new Dictionary<string, object>
				{
					["brep"] = brepShape.Path,
					["h"] = ((i.P("h") > 0.0) ? i.P("h") : Math.Clamp(num / 20.0, 0.4, 50.0)),
					["E"] = material.E,
					["nu"] = material.Nu
				});
				list2.Add(material);
			}
		}
		string text2 = ((i.T("bolts") == "") ? "tuerca" : i.T("bolts"));
		string text3 = ((i.T("grade") == "") ? "8.8" : i.T("grade"));
		double num2 = Proof(text3);
		(string field, string vtu) tuple2 = SimNode.OutFiles(ctx);
		string item3 = tuple2.field;
		string item4 = tuple2.vtu;
		Dictionary<string, object> dictionary = new Dictionary<string, object>();
		dictionary["parts"] = list;
		dictionary["fixed"] = SimNode.SurfaceFile(ctx, i.Port<TriSurface>("fixed"));
		dictionary["loads"] = new Dictionary<string, object>[1]
		{
			new Dictionary<string, object>
			{
				["tris"] = SimNode.SurfaceFile(ctx, i.Port<TriSurface>("load")),
				["force"] = new double[3]
				{
					i.P("fx"),
					i.P("fy"),
					i.P("fz")
				},
				["pressure"] = i.P("p")
			}
		};
		dictionary["contact"] = ((i.T("contact") == "") ? "rozamiento" : i.T("contact"));
		dictionary["mu"] = i.P("mu");
		dictionary["close"] = i.P("close");
		dictionary["detect"] = Math.Max(0.3, 2.0 * i.P("close"));
		Dictionary<string, object> dictionary2 = dictionary;
		Dictionary<string, object> dictionary3 = new Dictionary<string, object>();
		dictionary3["on"] = text2 != "ninguno";
		dictionary3["threaded"] = text2 == "roscado";
		Dictionary<string, object> dictionary4 = dictionary3;
		text = i.T("size");
		flag = (((text != null && text.Length == 0) || text == "auto") ? true : false);
		dictionary4["d"] = (flag ? 0.0 : double.Parse(i.T("size").Substring(1)));
		dictionary3["preload"] = i.P("preload");
		dictionary3["yield"] = num2;
		dictionary3["dw"] = i.P("dw");
		dictionary3["E"] = (text3.StartsWith('a') ? 193000 : 205000);
		dictionary2["bolts"] = dictionary3;
		dictionary["vtu"] = item4;
		dictionary["field"] = item3;
		JsonElement r = Engine.Shared.Call("assembly.solve", dictionary);
		NodeOutputs nodeOutputs = new NodeOutputs();
		nodeOutputs.Values["field"] = new SimField(item3)
		{
			VtuPath = item4
		};
		int num3 = 0;
		double num4 = double.MaxValue;
		foreach (JsonElement item5 in r.GetProperty("parts").EnumerateArray())
		{
			double num5 = item5.GetProperty("max_von_mises_mpa").GetDouble();
			nodeOutputs.Metrics[$"part_{num3 + 1}_von_mises_mpa"] = Math.Round(num5, 1);
			if (list2[num3].Yield > 0.0 && num5 > 0.0)
			{
				num4 = Math.Min(num4, list2[num3].Yield / num5);
			}
			num3++;
		}
		nodeOutputs.Metrics["max_von_mises_mpa"] = Math.Round(N("max_von_mises_mpa"), 2);
		if (num4 < double.MaxValue)
		{
			nodeOutputs.Metrics["safety_factor"] = Math.Round(num4, 3);
		}
		nodeOutputs.Metrics["max_displacement_mm"] = Math.Round(N("max_displacement_mm"), 5);
		List<JsonElement> list3 = r.GetProperty("bolts").EnumerateArray().ToList();
		nodeOutputs.Metrics["bolts"] = list3.Count;
		if (list3.Count > 0)
		{
			nodeOutputs.Metrics["bolt_size_mm"] = B(list3[0], "d");
			nodeOutputs.Metrics["bolt_preload_n"] = Math.Round(B(list3[0], "preload_n"));
			nodeOutputs.Metrics["bolt_torque_nm"] = Math.Round(0.2 * B(list3[0], "preload_n") * B(list3[0], "d") / 1000.0, 2);
			nodeOutputs.Metrics["bolt_max_axial_n"] = Math.Round(list3.Max((JsonElement b) => B(b, "axial_n")));
			nodeOutputs.Metrics["bolt_min_axial_n"] = Math.Round(list3.Min((JsonElement b) => B(b, "axial_n")));
			nodeOutputs.Metrics["bolt_max_shear_n"] = Math.Round(list3.Max((JsonElement b) => B(b, "shear_n")));
			nodeOutputs.Metrics["bolt_max_von_mises_mpa"] = Math.Round(list3.Max((JsonElement b) => B(b, "von_mises_mpa")), 1);
			nodeOutputs.Metrics["bolt_safety_factor"] = Math.Round(num2 / Math.Max(list3.Max((JsonElement b) => B(b, "von_mises_mpa")), 1E-06), 3);
			int num6 = 1;
			foreach (JsonElement item6 in list3.Take(24))
			{
				nodeOutputs.Metrics[$"bolt_{num6++}_axial_n"] = Math.Round(B(item6, "axial_n"));
			}
		}
		nodeOutputs.Metrics["contact_force_n"] = Math.Round(N("contact_force_n"));
		nodeOutputs.Metrics["contact_area_mm2"] = Math.Round(N("contact_area_mm2"), 1);
		nodeOutputs.Metrics["max_contact_mpa"] = Math.Round(N("max_contact_mpa"), 1);
		nodeOutputs.Metrics["opened_pct"] = Math.Round(N("opened_pct"), 1);
		nodeOutputs.Metrics["max_opening_um"] = Math.Round(1000.0 * N("max_opening_mm"), 2);
		text = i.T("contact");
		if (((text != null && text.Length == 0) || text == "rozamiento") ? true : false)
		{
			nodeOutputs.Metrics["friction_use_pct"] = Math.Round(N("friction_use_pct"), 1);
			nodeOutputs.Metrics["sliding_pct"] = Math.Round(N("sliding_pct"), 1);
		}
		nodeOutputs.Metrics["elements"] = r.GetProperty("elements").GetInt32();
		nodeOutputs.Metrics["dofs"] = r.GetProperty("dofs").GetInt32();
		nodeOutputs.Metrics["contact_iterations"] = r.GetProperty("iterations").GetInt32();
		nodeOutputs.Metrics["applied_force_n"] = Math.Round(N("applied_force_n"), 2);
		nodeOutputs.Metrics["reaction_error_pct"] = Math.Round(N("reaction_error_pct"), 4);
		nodeOutputs.Metrics["max_von_mises_gauss_mpa"] = Math.Round(N("max_von_mises_gauss_mpa"), 2);
		return nodeOutputs;
		static double B(JsonElement b, string k)
		{
			return b.GetProperty(k).GetDouble();
		}
		double N(string k)
		{
			return r.GetProperty(k).GetDouble();
		}
	}

	static AssemblyNode()
	{
		List<ParamOption> list = new List<ParamOption>();
		list.Add(new ParamOption("auto", "Automático (por el agujero)"));
		list.AddRange(new int[11]
		{
			3, 4, 5, 6, 8, 10, 12, 14, 16, 20,
			24
		}.Select((int m) => new ParamOption($"M{m}", $"M{m}")));
		Sizes = list.ToArray();
		Classes = new ParamOption[5]
		{
			new ParamOption("8.8", "8.8 (640 MPa)"),
			new ParamOption("10.9", "10.9 (940 MPa)"),
			new ParamOption("12.9", "12.9 (1100 MPa)"),
			new ParamOption("a2-70", "Inox A2-70 (450 MPa)"),
			new ParamOption("a4-80", "Inox A4-80 (600 MPa)")
		};
		Ends = new ParamOption[3]
		{
			new ParamOption("tuerca", "Con tuerca"),
			new ParamOption("roscado", "Roscado en la última pieza"),
			new ParamOption("ninguno", "Sin tornillos")
		};
	}
}
