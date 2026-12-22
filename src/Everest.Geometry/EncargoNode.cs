using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Everest.Core;

namespace Everest.Geometry;

/// <summary>
/// A whole part from a written brief: the engine's rule layer (motor/everest_engine/ingenieria) decides topology, diameters
/// and walls from physics and manufacturing rules, simulates the result and corrects it. The output is one exact solid.
/// </summary>
public sealed class EncargoNode : BrepNode
{
	private static readonly ParamOption[] Nudos =
	[
		new ParamOption("everest", "EVEREST"),
		new ParamOption("auto", "Rhino si está instalado"),
		new ParamOption("rhino", "Rhino")
	];

	public override string Id => "ing.encargo";

	public override string Label => "Pieza desde un encargo";

	public override string Category => "Diseño por reglas";

	public override string DefaultGroup => "concepto";

	public override bool Heavy => true;

	public override string Description => "Escribe qué necesitas y EVEREST diseña la pieza: reglas de física y de fabricación deciden recorrido, diámetros y espesores, y la simulación los corrige. De momento, manifolds impresos o mecanizados. Caras simples exactas y nudos orgánicos, en un solo sólido.";

	public override IReadOnlyList<ParamDef> Params =>
	[
		new("texto", "Encargo", ParamKind.Text, 0, Help: "Qué pieza necesitas, con tus palabras: fluido, caudal, presión, entrada, salidas, espacio, proceso y material. Ejemplo: «Manifold de agua a 20 L/min y 10 bar, entrada a la izquierda G1/2, 4 salidas arriba G1/4, impreso en aluminio, espacio 200x100x80»", DefaultText: ""),
		new("datos", "Datos (JSON)", ParamKind.Text, 0, Help: "Opcional. Lo que haya aquí manda sobre el texto: un encargo ya confirmado o los datos leídos de un croquis", DefaultText: ""),
		new("caudal_l_min", "Caudal", ParamKind.Number, 0, 0, Help: "En L/min. 0 usa el del encargo. Sirve para barrer variantes"),
		new("presion_bar", "Presión", ParamKind.Number, 0, 0, Help: "En bar. 0 usa la del encargo"),
		new("vueltas", "Vueltas de simulación", ParamKind.Integer, 0, 0, 8, Help: "0: solo reglas, unos segundos. 1 o más: FEA y CFD de la pieza y corrección, unos 2 minutos por vuelta"),
		new("nudos", "Superficie de los nudos", ParamKind.Text, 0, Help: "Quién convierte los nudos orgánicos en superficies NURBS", DefaultText: "everest", Options: Nudos),
		new("previo", "Resultado ya calculado", ParamKind.Text, 0, Help: "Carpeta de un encargo ya generado. Se reutiliza si el encargo no ha cambiado", DefaultText: "")
	];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		var datos = string.IsNullOrWhiteSpace(i.T("datos")) ? new JsonObject() : JsonNode.Parse(i.T("datos")) as JsonObject
			?? throw new ArgumentException("Los datos del encargo tienen que ser un objeto JSON");
		foreach (var k in new[] { "caudal_l_min", "presion_bar" })
		{
			if (i.P(k) > 0) datos[k] = i.P(k);
		}
		int vueltas = (int)i.P("vueltas");
		var carpeta = Kernel(ctx).NewWorkFile("encargo", "");
		var o = Run(ctx, "encargo.brep", new()
		{
			["texto"] = i.T("texto"), ["datos"] = datos, ["carpeta"] = carpeta, ["vueltas"] = Math.Max(vueltas, 1), ["simular"] = vueltas > 0,
			["nudos"] = i.T("nudos"), ["previo"] = string.IsNullOrWhiteSpace(i.T("previo")) ? "" : Path.GetFullPath(Path.Combine(ProjectPaths.Dir, i.T("previo").Trim()))
		}, out var r);
		var d = r.GetProperty("resultado");
		o.Metrics["mass_g"] = Math.Round(d.GetProperty("masa_g").GetDouble(), 1);
		o.Metrics["cumple"] = d.GetProperty("cumple").GetBoolean() ? 1 : 0;
		o.Metrics["exact_area_pct"] = Math.Round(d.GetProperty("ficha").GetProperty("area_exacta_pct").GetDouble(), 1);
		var h = d.GetProperty("historial")[d.GetProperty("vuelta").GetInt32() - 1];
		foreach (var (de, a) in new[] { ("tension_mpa", "max_von_mises_mpa"), ("desviacion_reparto_pct", "flow_deviation_pct"), ("pared_min_mm", "min_wall_mm"), ("voladizo_mm2", "overhang_area_mm2") })
		{
			if (h.TryGetProperty(de, out var v) && v.ValueKind == JsonValueKind.Number) o.Metrics[a] = Math.Round(v.GetDouble(), 3);
		}
		var p = h.TryGetProperty("perdida_corregida_pa", out var c) ? c : h.GetProperty("modelo_1d").GetProperty("perdida_pa");
		o.Metrics["pressure_drop_bar"] = Math.Round(p.GetDouble() / 1e5, 4);
		return o;
	}
}

/// <summary>
/// A Grasshopper definition recomputed by a Rhino that EVEREST runs in the background: no AI and nobody in front of it.
/// The definition keeps its own logic and plug-ins; EVEREST owns the parameter values and gets an exact solid back.
/// </summary>
public sealed class GrasshopperNode : BrepNode
{
	public override string Id => "gh.definicion";

	public override string Label => "Grasshopper";

	public override string Category => "Conectores";

	public override bool Heavy => true;

	public override string Description => "Recalcula una definición de Grasshopper (.gh o .ghx) con Rhino en segundo plano y trae el sólido como B-rep exacto. Necesita Rhino 7 u 8 en el equipo; los valores los pone EVEREST y la definición puede usar cualquier plugin instalado.";

	public override IReadOnlyList<ParamDef> Params =>
	[
		new("path", "Definición", ParamKind.Text, 0, Help: "Ruta del .gh o .ghx", DefaultText: ""),
		new("entradas", "Entradas", ParamKind.Text, 0, Help: "Una por línea, con el nombre del deslizador, panel, lista o interruptor: «Potencia [kW] = 800». Con «= p1» toma el valor del parámetro P1", DefaultText: ""),
		new("salida", "Salida con el sólido", ParamKind.Text, 0, Help: "Nombre del parámetro o de la salida del componente que da el sólido. Ejemplo: COLECTOR", DefaultText: ""),
		new("medidas", "Salidas con números", ParamKind.Text, 0, Help: "Opcional, separadas por comas: se leen como métricas del nodo", DefaultText: ""),
		new("p1", "P1", ParamKind.Number, 0), new("p2", "P2", ParamKind.Number, 0), new("p3", "P3", ParamKind.Number, 0), new("p4", "P4", ParamKind.Number, 0)
	];

	private static string Resolve(NodeInputs i) => ProjectPaths.Resolve(i.T("path"), "la definición de Grasshopper");

	public override string ExtraKey(NodeInputs i) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Resolve(i))))[..16];

	/// <summary>«nombre = valor» por línea → datos para la definición. Números, sí/no, p1…p4 o texto.</summary>
	public static JsonObject Entradas(string texto, Func<string, double> p)
	{
		var o = new JsonObject();
		foreach (var linea in texto.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			int k = linea.LastIndexOf('=');
			if (k <= 0) throw new ArgumentException($"No entiendo la entrada «{linea}»: escribe «nombre = valor»");
			string n = linea[..k].Trim(), v = linea[(k + 1)..].Trim();
			o[n] = v is "p1" or "p2" or "p3" or "p4" ? p(v)
				: double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x
				: v.ToLowerInvariant() is "sí" or "si" or "true" ? true : v.ToLowerInvariant() is "no" or "false" ? false : v;
		}
		return o;
	}

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		if (string.IsNullOrWhiteSpace(i.T("salida"))) throw new ArgumentException("Indica qué salida de la definición da el sólido");
		var medidas = i.T("medidas").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		var o = Run(ctx, "rhino.brep", new()
		{
			["archivo"] = Resolve(i), ["entradas"] = Entradas(i.T("entradas"), i.P), ["salida"] = i.T("salida").Trim(), ["extra"] = medidas,
			["carpeta"] = Kernel(ctx).NewWorkFile("gh", "")
		}, out var r);
		var sal = r.GetProperty("gh").GetProperty("salidas");
		foreach (var m in medidas)
		{
			var n = sal.GetProperty(m).GetProperty("numeros");
			if (n.GetArrayLength() > 0) o.Metrics[m] = Math.Round(n[0].GetDouble(), 6);
		}
		return o;
	}
}
