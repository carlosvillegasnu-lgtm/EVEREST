using System;
using System.Collections.Generic;
using System.Text.Json;
using Everest.Core;

namespace Everest.Geometry;

public sealed class HomogenizeNode : NodeType
{
	public override string Id => "lat.homogenize";

	public override string Label => "Homogeneizar celda";

	public override string Category => "Lattices";

	public override string Description => "Calcula la rigidez equivalente de un tipo de celda (homogeneización periódica) y la ajusta a E*/E = C·ρⁿ. Compara con la tabla que usa el lattice graduado.";

	public override bool Heavy => true;

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[3];
			IReadOnlyList<ParamOption> types = TpmsNode.Types;
			array[0] = new ParamDef("type", "Tipo", ParamKind.Text, 0.0, null, null, null, "gyroid", types);
			array[1] = new ParamDef("n", "Resolución (vóxeles por celda)", ParamKind.Integer, 36.0, 16.0, 80.0);
			array[2] = new ParamDef("nu", "Poisson del material", ParamKind.Number, 0.3, 0.0, 0.49);
			return Lista.De<ParamDef>(array);
		}
	}

	public override IReadOnlyList<PortDef> Outputs => Array.Empty<PortDef>();

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		string text = i.T("type");
		JsonElement jsonElement = Engine.Shared.Call("lattice.homogenize", new Dictionary<string, object>
		{
			["type"] = text,
			["n"] = (int)i.P("n"),
			["nu"] = i.P("nu")
		});
		NodeOutputs nodeOutputs = new NodeOutputs();
		nodeOutputs.Metrics["fit_C"] = Math.Round(jsonElement.GetProperty("fit_C").GetDouble(), 4);
		nodeOutputs.Metrics["fit_n"] = Math.Round(jsonElement.GetProperty("fit_n").GetDouble(), 4);
		nodeOutputs.Metrics["rho_a"] = Math.Round(jsonElement.GetProperty("rho_a").GetDouble(), 4);
		nodeOutputs.Metrics["rho_b"] = Math.Round(jsonElement.GetProperty("rho_b").GetDouble(), 4);
		double num = 0.0;
		foreach (JsonElement item in jsonElement.GetProperty("rows").EnumerateArray())
		{
			double num2 = item.GetProperty("t_over_c").GetDouble();
			double value = item.GetProperty("rho").GetDouble();
			double num3 = item.GetProperty("E_rel").GetDouble();
			string text2 = $"{num2:0.00}".Replace(',', '.');
			nodeOutputs.Metrics["densidad_t" + text2] = Math.Round(value, 4);
			nodeOutputs.Metrics["rigidez_t" + text2] = Math.Round(num3, 4);
			double num4 = LatticeTable.Stiffness(text, LatticeTable.Density(text, num2));
			if (num3 > 0.0)
			{
				num = Math.Max(num, Math.Abs(num4 / num3 - 1.0));
			}
		}
		nodeOutputs.Metrics["tabla_desviacion_pct"] = Math.Round(100.0 * num, 2);
		return nodeOutputs;
	}
}
