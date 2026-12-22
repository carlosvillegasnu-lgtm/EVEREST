using System;
using System.ComponentModel;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using ModelContextProtocol.Server;

[McpServerToolType]
public sealed class SherpaTools(HttpClient http)
{
	private static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions
	{
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	private async Task<string> Call(HttpMethod method, string path, object? body = null)
	{
		_ = 1;
		try
		{
			using HttpRequestMessage req = new HttpRequestMessage(method, path);
			if (body != null)
			{
				req.Content = new StringContent((body is string text) ? text : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
			}
			using HttpResponseMessage res = await http.SendAsync(req);
			string text2 = await res.Content.ReadAsStringAsync();
			if (!res.IsSuccessStatusCode)
			{
				return "ERROR: " + text2;
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(text2);
			return JsonSerializer.Serialize(jsonDocument.RootElement, Pretty);
		}
		catch (HttpRequestException)
		{
			return "ERROR: Everest no está abierto. Arráncalo con iniciar.bat y vuelve a intentarlo.";
		}
	}

	[McpServerTool(Name = "catalogo")]
	[Description("Lista los tipos de nodo disponibles en Everest con sus parámetros (unidades canónicas: mm y grados), entradas y salidas. Úsalo antes de construir un grafo.")]
	public Task<string> Catalogo()
	{
		return Call(HttpMethod.Get, "api/catalog");
	}

	[McpServerTool(Name = "estado")]
	[Description("Devuelve el estado del proyecto: grafo de diseño (nodos, parámetros, conexiones), mapa de proceso, último informe de evaluación (qué se calculó y qué salió de caché, volumen y tamaño de cada nodo) y registro de acciones.")]
	public Task<string> Estado()
	{
		return Call(HttpMethod.Get, "api/state");
	}

	[McpServerTool(Name = "aplicar")]
	[Description("Aplica un lote de operaciones sobre el grafo de diseño de forma atómica (o todas o ninguna), espera a la evaluación y devuelve el informe.\nops_json es un array JSON. Operaciones:\n{\"op\":\"add_node\",\"type\":\"geo.tube\",\"id\":\"tubo\",\"label\":\"Tubo principal\",\"params\":{\"d\":\"20 mm\",\"wall\":\"1 mm\"},\"x\":100,\"y\":100}\n{\"op\":\"set_params\",\"node\":\"tubo\",\"params\":{\"wall\":\"1.5 mm\"}}\n{\"op\":\"connect\",\"from\":\"tubo\",\"to\":\"union1\",\"to_port\":\"a\"}   (from_port por defecto \"out\")\n{\"op\":\"disconnect\",\"to\":\"union1\",\"to_port\":\"a\"}\n{\"op\":\"remove_node\",\"node\":\"tubo\"}\n{\"op\":\"rename_node\",\"node\":\"tubo\",\"label\":\"…\"}\n{\"op\":\"move_node\",\"node\":\"tubo\",\"x\":300,\"y\":120}\n{\"op\":\"set_engine\",\"node\":\"resta1\",\"engine\":\"voxel\"}   (exacto o voxel: cambia de motor una operación que existe en los dos y lo que cuelga de ella si hace falta)\n{\"op\":\"set_display\",\"node\":\"pieza\"}   (nodo que se ve en el visor)\n{\"op\":\"set_setting\",\"key\":\"voxel_mm\",\"value\":\"0.2\"}   {\"op\":\"set_setting\",\"key\":\"material\",\"value\":\"in718\"}\n{\"op\":\"add_requirement\",\"name\":\"Masa máxima\",\"node\":\"pieza\",\"metric\":\"mass_g\",\"criterion\":\"<=\",\"value\":250}   (métricas: mass_g, volume_mm3, size_x_mm, size_y_mm, size_z_mm, overhang_area_mm2, overhang_pct, thin_volume_mm3; criterion <=, >= o = con \"tolerance\")\n{\"op\":\"update_requirement\",\"id\":\"req1\",\"value\":200}   {\"op\":\"remove_requirement\",\"id\":\"req1\"}\n{\"op\":\"set_group\",\"node\":\"pieza\",\"group\":\"analisis\"}   {\"op\":\"add_frame\",\"label\":\"Canal\",\"nodes\":[\"a\",\"b\"]}   {\"op\":\"message\",\"text\":\"…\"}\nMuchas operaciones tienen gemelo exacto (brep.*) y de vóxel (geo.*): usa brep.* salvo que la pieza venga de un lattice o de una optimización. Patrones y simetría también (brep.pattern_polar, brep.pattern_linear, brep.mirror).\nConjuntos: sim.assembly (entran \"a\", \"b\", \"c\" opcional, piezas exactas ya colocadas; \"fixed\" y \"load\", superficies con from_port \"surf\"; sale \"field\"). Pone un tornillo en cada agujero que coincide.\nFabricación (puertos con nombre, usa from_port/to_port): proc.machine (sale \"machine\") → proc.build (entra \"part\", \"part2\".., \"machine\"; sale \"build\")\n→ proc.supports (entra/sale \"build\"; type: bloque, conos, arbol, macizo) → proc.slice (entra \"build\"; sale \"layers\": CLI y tiempo; zones=1 separa up-skin y down-skin) y proc.simulate (entra \"build\" y opcional \"machine\"; sale \"field\").\nproc.orient va antes de proc.build (entra \"part\", sale \"out\"). proc.heat entra \"build\". proc.calibrate sale \"build\", \"machine\" y \"field\". proc.predeform entra \"build\", sale \"out\", \"build\" y \"field\".\nEjemplo: {\"op\":\"connect\",\"from\":\"placa\",\"from_port\":\"build\",\"to\":\"soportes\",\"to_port\":\"build\"}\nMétricas útiles para requisitos: support_volume_mm3, build_time_h, max_displacement_mm, max_recoater_rise_mm, max_residual_stress_mpa, heat_risk_pct, deviation_after_mm.\nSi el cálculo dura más de 90 s, devuelve \"still_evaluating\" con el progreso: consulta luego con \"estado\" (no repitas la operación).\nLos valores admiten unidades (\"2 cm\", \"0.5 in\", \"45 deg\"). Los ids: minúsculas, números, - y _. Coloca los nodos de izquierda a derecha según el flujo (x en pasos de ~260).")]
	public Task<string> Aplicar([Description("Array JSON de operaciones")] string ops_json)
	{
		return Call(HttpMethod.Post, "api/ops?wait=true", ops_json);
	}

	[McpServerTool(Name = "deshacer")]
	[Description("Deshace el último cambio del grafo de diseño.")]
	public Task<string> Deshacer()
	{
		return Call(HttpMethod.Post, "api/undo?wait=true");
	}

	[McpServerTool(Name = "rehacer")]
	[Description("Rehace el último cambio deshecho.")]
	public Task<string> Rehacer()
	{
		return Call(HttpMethod.Post, "api/redo?wait=true");
	}

	[McpServerTool(Name = "paso_proceso")]
	[Description("Actualiza un paso del mapa de proceso (requisitos, concepto, diseno, analisis, optimizacion, fabricabilidad, job, fabricacion, verificacion, aprendizaje). Estado: pending, in_progress, ok o fail. La nota explica qué falta o qué se ha comprobado.")]
	public Task<string> PasoProceso(string paso, string estado, string? nota = null)
	{
		return Call(HttpMethod.Post, "api/process/" + paso, new
		{
			status = estado,
			note = nota
		});
	}

	[McpServerTool(Name = "exportar_stl")]
	[Description("Exporta a STL el resultado de un nodo y devuelve la ruta del fichero.")]
	public Task<string> ExportarStl(string nodo)
	{
		return Call(HttpMethod.Post, "api/export/" + nodo);
	}

	[McpServerTool(Name = "exportar")]
	[Description("Exporta el resultado de un nodo en el formato pedido y devuelve la ruta: step (B-rep exacto), stl, 3mf (placa: piezas y soportes como objetos separados), cli (capas con contornos y rayado, de «Corte y rayado» o de un sólido) o vtu (resultados de simulación).")]
	public Task<string> Exportar(string nodo, string formato)
	{
		return Call(HttpMethod.Post, "api/export/" + nodo + "?format=" + Uri.EscapeDataString(formato));
	}

	[McpServerTool(Name = "capa")]
	[Description("Resumen de una capa de un nodo «Corte y rayado»: altura, número de contornos y de pasadas de pieza y de soporte. Útil para revisar una zona concreta de la construcción.")]
	public async Task<string> Capa(string nodo, int indice)
	{
		string text = await Call(HttpMethod.Get, $"api/layer/{nodo}?i={indice}");
		try
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(text);
			JsonElement rootElement = jsonDocument.RootElement;
			return JsonSerializer.Serialize(new
			{
				capa = rootElement.GetProperty("index").GetInt32() + 1,
				de = rootElement.GetProperty("count").GetInt32(),
				z_mm = rootElement.GetProperty("z").GetDouble(),
				contornos_pieza = rootElement.GetProperty("contours").GetArrayLength(),
				pasadas_pieza = rootElement.GetProperty("hatch").GetArrayLength() / 4,
				contornos_soporte = rootElement.GetProperty("support_contours").GetArrayLength(),
				pasadas_soporte = rootElement.GetProperty("support_hatch").GetArrayLength() / 4
			});
		}
		catch
		{
			return text;
		}
	}

	[McpServerTool(Name = "estudio_condiciones")]
	[Description("Apoyos y cargas de un nodo «Estudio» (sim.study) tal como caen en la pieza: tipo, caras, centro, normal, área y fuerza resultante de cada una. Para definirlos edita los textos «conditions» y «cases» del nodo con «aplicar» (JSON: [{id, name, kind: fijo|rodillo|fuerza|presion|gravedad, seeds: [[x,y,z]] o faces: [n], vector: [Fx,Fy,Fz] o dir: normal con value}], casos [{name, weight, conditions: [ids]}]).")]
	public Task<string> EstudioCondiciones(string nodo)
	{
		return Call(HttpMethod.Get, "api/study/" + nodo + "/conditions");
	}

	[McpServerTool(Name = "estudio_resolver")]
	[Description("Resuelve un nodo «Estudio» (equivale a pulsar «Resolver»). Después usa «estudio_informe».")]
	public Task<string> EstudioResolver(string nodo)
	{
		return Call(HttpMethod.Post, "api/study/" + nodo + "/solve", new { });
	}

	[McpServerTool(Name = "estudio_informe")]
	[Description("Informe de un estudio resuelto: ficha del solver (elementos, calidad de malla, librería), resultados por caso de carga (Von Mises, principales, desplazamiento, reacciones, coeficiente de seguridad), modos con masa efectiva y convergencia.")]
	public Task<string> EstudioInforme(string nodo)
	{
		return Call(HttpMethod.Get, "api/study/" + nodo + "/report");
	}

	[McpServerTool(Name = "verificar_solver")]
	[Description("Verifica los solvers contra soluciones analíticas (voladizo con carga en punta y peso propio, primera frecuencia, tubo de Lamé a presión). Devuelve teoría, cálculo y error de cada caso.")]
	public Task<string> VerificarSolver()
	{
		return Call(HttpMethod.Post, "api/verify", new { });
	}

	[McpServerTool(Name = "actividad")]
	[Description("Qué está calculando EVEREST ahora: nodos en marcha con su progreso (por ejemplo la iteración y el volumen de una optimización topológica) y el tiempo gastado por librería.")]
	public Task<string> Actividad()
	{
		return Call(HttpMethod.Get, "api/activity?max=20");
	}

	[McpServerTool(Name = "rendimiento")]
	[Description("Datos del equipo (CPU, núcleos, RAM, GPU que usa para los lattices) y las últimas pruebas de rendimiento. Con medir=true lanza una prueba nueva (1–3 minutos).")]
	public Task<string> Rendimiento(bool medir = false)
	{
		if (!medir)
		{
			return Call(HttpMethod.Get, "api/benchmark");
		}
		return Call(HttpMethod.Post, "api/benchmark", new { });
	}

	[McpServerTool(Name = "explorar_variantes")]
	[Description("Explorador de variantes: barre uno o dos parámetros numéricos y recalcula el proyecto en cada variante, en segundo plano. barridos_json: [{\"node\": \"id\", \"param\": \"nombre\", \"values\": [1, 2, 3]}]. Sin barridos, devuelve el estado y la tabla de resultados (métricas de cada nodo por variante).")]
	public Task<string> ExplorarVariantes(string? barridos_json = null, string? nodo_galeria = null)
	{
		if (!string.IsNullOrWhiteSpace(barridos_json))
		{
			return Call(HttpMethod.Post, "api/explore", "{\"sweeps\":" + barridos_json + ((nodo_galeria == null) ? "" : (",\"show\":\"" + nodo_galeria + "\"")) + "}");
		}
		return Call(HttpMethod.Get, "api/explore");
	}

	[McpServerTool(Name = "aplicar_variante")]
	[Description("Pone en el proyecto los parámetros de una variante del explorador (por su número, empezando en 0).")]
	public Task<string> AplicarVariante(int indice)
	{
		return Call(HttpMethod.Post, $"api/explore/apply/{indice}", new { });
	}

	[McpServerTool(Name = "openfoam")]
	[Description("Dice si OpenFOAM está instalado (en Windows, dentro de WSL) y cómo instalarlo. Hace falta para «CFD turbulento» y para el CFD laminar con OpenFOAM.")]
	public Task<string> OpenFoam()
	{
		return Call(HttpMethod.Get, "api/openfoam");
	}

	[McpServerTool(Name = "encargo_leer")]
	[Description("Primer paso para diseñar una pieza a partir de lo que pide la persona, con texto o con un croquis suyo. No genera nada: devuelve lo que EVEREST ha entendido, lo que ha supuesto y un dibujo acotado (SVG) para que la persona lo confirme; también aparece en la pantalla «Encargo» de EVEREST.\nPasa en «texto» lo que ha escrito la persona, tal cual. Si hay un croquis (foto o dibujo), léelo tú y pasa en «datos_json» SOLO lo que se ve en él; no inventes medidas ni calcules dimensiones: lo que falte lo supone EVEREST y lo dice.\ndatos_json (todo opcional): {\"nombre\":\"Manifold\",\"proceso\":\"lpbf|cnc\",\"material\":\"alsi10mg|ss316l|ti64|in718|in625|ph174|al6082\",\"fluido\":\"agua|aceite|glicol|queroseno|aire\",\"caudal_l_min\":20,\"presion_bar\":10,\"temperatura_c\":20,\n\"espacio\":{\"min\":[0,0,0],\"max\":[200,100,80]},\"entrada\":{\"cara\":\"izquierda\",\"rosca\":\"G1/2\"},\"salidas\":{\"cara\":\"arriba\",\"n\":4,\"rosca\":\"G1/4\",\"paso\":45},\n\"anclajes\":{\"n\":4,\"tornillo\":\"M5\"},\"obstaculos\":[{\"x\":60,\"y\":50,\"d\":18}]}. Caras: izquierda (−X), derecha (+X), delante (−Y), detras (+Y), abajo, arriba. Para bocas en posiciones concretas usa listas: \"salidas\":[{\"pos\":[30,50,80],\"cara\":\"arriba\",\"rosca\":\"G1/4\"},…]. Medidas en mm.")]
	public Task<string> EncargoLeer([Description("Lo que ha escrito la persona")] string? texto = null, [Description("Objeto JSON con lo leído en el croquis o corregido por la persona")] string? datos_json = null)
	{
		JsonElement? datos = null;
		if (!string.IsNullOrWhiteSpace(datos_json))
		{
			try
			{
				datos = JsonDocument.Parse(datos_json).RootElement.Clone();
			}
			catch (JsonException ex)
			{
				return Task.FromResult("ERROR: datos_json no es JSON válido: " + ex.Message);
			}
		}
		return Call(HttpMethod.Post, "api/encargo/leer", new { texto, datos });
	}

	[McpServerTool(Name = "encargo_generar")]
	[Description("Genera la pieza de un encargo YA CONFIRMADO por la persona: pasa el objeto «encargo» que devolvió «encargo_leer», sin retocar números. Las reglas de EVEREST deciden recorrido, diámetros y espesores; la simulación (FEA y, si hay OpenFOAM, CFD) los corrige durante varias vueltas. Tarda unos 2 minutos por vuelta: devuelve un id; consulta con «encargo_estado». nudos: everest, rhino o auto.")]
	public Task<string> EncargoGenerar(string encargo_json, bool simular = true, int vueltas = 4, string nudos = "everest")
	{
		try
		{
			var encargo = JsonDocument.Parse(encargo_json).RootElement.Clone();
			return Call(HttpMethod.Post, "api/encargo/generar", new { encargo, simular, vueltas, nudos });
		}
		catch (JsonException ex)
		{
			return Task.FromResult("ERROR: encargo_json no es JSON válido: " + ex.Message);
		}
	}

	[McpServerTool(Name = "encargo_estado")]
	[Description("Estado y resultado de un encargo: si cumple y qué se ha comprobado, avisos, lo que queda sin comprobar, historial de vueltas, ficheros (STEP con caras exactas y nudos NURBS en un solo sólido, STEP para imprimir con sobrematerial, informe) y su carpeta. Sin id, lista los encargos del proyecto. Di a la persona también lo que no cumple y lo que no se ha comprobado.")]
	public Task<string> EncargoEstado(string? id = null)
	{
		return Call(HttpMethod.Get, string.IsNullOrWhiteSpace(id) ? "api/encargo/lista" : "api/encargo/" + Uri.EscapeDataString(id));
	}

	[McpServerTool(Name = "encargo_al_lienzo")]
	[Description("Pone un encargo terminado en el lienzo como nodo «Pieza desde un encargo», que sigue siendo editable y se puede conectar con otros nodos.")]
	public Task<string> EncargoAlLienzo(string id)
	{
		return Call(HttpMethod.Post, "api/encargo/" + Uri.EscapeDataString(id) + "/lienzo");
	}

	[McpServerTool(Name = "reglas")]
	[Description("Catálogo de reglas de ingeniería de EVEREST: fórmula, fuente, rango en el que valen y con qué simulación se comprueban.")]
	public Task<string> Reglas()
	{
		return Call(HttpMethod.Get, "api/encargo/reglas");
	}

	[McpServerTool(Name = "grasshopper_leer")]
	[Description("Abre una definición .gh con el Rhino en segundo plano de EVEREST (no toca el que tenga abierto la persona) y devuelve sus entradas (con valor y límites), sus salidas y los plugins que usa. Después crea un nodo «gh.definicion» con «aplicar»: se recalcula sin IA cada vez que cambia un valor.")]
	public Task<string> GrasshopperLeer(string ruta)
	{
		return Call(HttpMethod.Post, "api/grasshopper/leer", new { archivo = ruta });
	}
}
