using Everest.Core;
using Everest.Geometry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Everest.Api;

/// <summary>
/// Briefs: read (nothing is generated), confirmed by the person, then generated in the background with an engine of their
/// own, so the rest of EVEREST keeps working. Every brief leaves its files in the project, under «encargos».
/// </summary>
public sealed class Encargos(EverestService svc) : IDisposable
{
	public sealed class Trabajo
	{
		public required string Id { get; init; }

		public required string Nombre { get; init; }

		public string Estado { get; set; } = "en_cola";

		public string? Error { get; set; }

		public JsonElement? Resultado { get; set; }

		public DateTime Inicio { get; } = DateTime.Now;

		public DateTime? Fin { get; set; }

		internal NodeProgress Progreso { get; init; } = null!;

		internal CancellationTokenSource Corte { get; } = new();

		public string? Paso => Progreso.Text;

		public double Fraccion => Progreso.Fraction;

		public double Segundos => Math.Round(((Fin ?? DateTime.Now) - Inicio).TotalSeconds, 1);
	}

	private readonly ConcurrentDictionary<string, Trabajo> _trabajos = new();

	private readonly SemaphoreSlim _uno = new(1);

	private readonly Lazy<Engine> _motor = new(() => new Engine());

	private readonly Lazy<Engine> _lector = new(() => new Engine());

	/// <summary>Last brief read, by the page or by Sherpa: the page shows it so that the person confirms it.</summary>
	public JsonElement? Ultimo { get; private set; }

	public long Lecturas { get; private set; }

	public string Carpeta => Path.Combine(svc.Project.Folder, "encargos");

	public JsonElement Pide(string orden, object? datos = null) => _lector.Value.Call(orden, datos, TimeSpan.FromMinutes(5));

	public JsonElement Lee(JsonElement cuerpo)
	{
		var r = Pide("encargo.leer", cuerpo);
		Ultimo = r;
		Lecturas++;
		return r;
	}

	public Trabajo Genera(JsonElement cuerpo)
	{
		if (!cuerpo.TryGetProperty("encargo", out var enc) || enc.ValueKind != JsonValueKind.Object) throw new ArgumentException("Falta el encargo confirmado");
		string id = DateTime.Now.ToString("yyyyMMdd-HHmmss");
		for (int k = 2; _trabajos.ContainsKey(id) || Directory.Exists(Path.Combine(Carpeta, id)); k++) id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + k;
		var t = new Trabajo { Id = id, Nombre = enc.TryGetProperty("nombre", out var n) ? n.GetString() ?? "Pieza" : "Pieza", Progreso = new NodeProgress("encargo:" + id) };
		_trabajos[id] = t;
		var args = JsonNode.Parse(cuerpo.GetRawText())!.AsObject();
		args["carpeta"] = Path.Combine(Carpeta, id);
		_ = Task.Run(async () =>
		{
			try
			{
				await _uno.WaitAsync(t.Corte.Token);
				try
				{
					t.Estado = "calculando";
					EvalCancel.Current = t.Corte.Token;
					NodeProgress.Current = t.Progreso;
					t.Resultado = _motor.Value.Call("encargo.generar", args, TimeSpan.FromHours(4));
					t.Estado = "listo";
				}
				finally
				{
					NodeProgress.Current = null;
					_uno.Release();
				}
			}
			catch (OperationCanceledException)
			{
				t.Estado = "parado";
			}
			catch (Exception ex)
			{
				t.Estado = "error";
				t.Error = ex.Message;
			}
			t.Fin = DateTime.Now;
		});
		return t;
	}

	public Trabajo? Mira(string id)
	{
		if (_trabajos.TryGetValue(id, out var t)) return t;
		var f = Fichero(id, "resultado.json");
		if (f == null) return null;
		using var d = JsonDocument.Parse(File.ReadAllText(f));
		return new Trabajo { Id = id, Nombre = d.RootElement.GetProperty("nombre").GetString() ?? id, Estado = "listo", Progreso = new NodeProgress("encargo:" + id), Resultado = d.RootElement.Clone(), Fin = File.GetLastWriteTime(f) };
	}

	public bool Para(string id)
	{
		if (!_trabajos.TryGetValue(id, out var t) || t.Fin != null) return false;
		t.Corte.Cancel();
		return true;
	}

	public IEnumerable<object> Lista()
	{
		var enDisco = Directory.Exists(Carpeta) ? Directory.GetDirectories(Carpeta).Select(d => Path.GetFileName(d)!) : [];
		return enDisco.Union(_trabajos.Keys).OrderDescending().Take(50).Select(id =>
		{
			var t = Mira(id);
			return (object)new { Id = id, Nombre = t?.Nombre ?? id, Estado = t?.Estado ?? "incompleto", Cumple = t?.Resultado is { } r ? r.GetProperty("cumple").GetBoolean() : (bool?)null };
		});
	}

	/// <summary>A file of a brief. Only names inside its own folder.</summary>
	public string? Fichero(string id, string nombre)
	{
		if (id != Path.GetFileName(id) || nombre != Path.GetFileName(nombre) || id.StartsWith('.') || nombre.StartsWith('.')) return null;
		var f = Path.Combine(Carpeta, id, nombre);
		return File.Exists(f) ? f : null;
	}

	/// <summary>Puts a finished brief on the canvas as a node that can still be edited; it reuses the result while the brief is the same.</summary>
	public string AlLienzo(string id, string actor)
	{
		var enc = Fichero(id, "encargo.json") ?? throw new ArgumentException("Ese encargo no ha terminado");
		var opciones = Mira(id)?.Resultado is { } r && r.TryGetProperty("opciones", out var o) ? o : default;
		var usados = svc.Project.Graph.Nodes.Select(n => n.Id).ToHashSet();
		string nodo = "encargo";
		for (int k = 2; usados.Contains(nodo); k++) nodo = "encargo" + k;
		var p = new Dictionary<string, object>
		{
			["datos"] = File.ReadAllText(enc), ["previo"] = Path.Combine("encargos", id), ["vueltas"] = opciones.ValueKind == JsonValueKind.Object ? opciones.GetProperty("vueltas").GetInt32() : 0,
			["nudos"] = opciones.ValueKind == JsonValueKind.Object ? opciones.GetProperty("nudos").GetString()! : "everest"
		};
		var ops = JsonSerializer.Serialize(new object[] { new { op = "add_node", type = "ing.encargo", id = nodo, label = Mira(id)!.Nombre, @params = p }, new { op = "set_display", node = nodo } });
		svc.Apply(JsonSerializer.Deserialize<List<GraphOp>>(ops, DesignGraph.Json)!, actor);
		return nodo;
	}

	public void Dispose()
	{
		foreach (var t in _trabajos.Values) t.Corte.Cancel();
		if (_motor.IsValueCreated) _motor.Value.Dispose();
		if (_lector.IsValueCreated) _lector.Value.Dispose();
	}
}

public static class EncargosApi
{
	public static void Map(WebApplication app, Encargos e)
	{
		app.MapGet("/encargo", () => Results.File(Path.Combine(Portable.Home, "wwwroot", "encargo", "index.html"), "text/html; charset=utf-8"));
		app.MapGet("/api/encargo/capacidades", () => Intenta(() => e.Pide("encargo.capacidades")));
		app.MapGet("/api/encargo/reglas", () => Intenta(() => e.Pide("encargo.reglas")));
		app.MapPost("/api/encargo/leer", (JsonElement c) => Intenta(() => e.Lee(c)));
		app.MapGet("/api/encargo/ultimo", () => Results.Ok(new { e.Lecturas, Leido = e.Ultimo }));
		app.MapPost("/api/encargo/generar", (JsonElement c) => Intenta(() => e.Genera(c)));
		app.MapGet("/api/encargo/lista", () => Intenta(() => e.Lista().ToList()));
		app.MapGet("/api/encargo/{id}", (string id) => e.Mira(id) is { } t ? Results.Ok(t) : Results.NotFound(new { error = $"No hay ningún encargo «{id}»" }));
		app.MapPost("/api/encargo/{id}/parar", (string id) => Results.Ok(new { Parado = e.Para(id) }));
		app.MapPost("/api/encargo/{id}/lienzo", (string id, HttpContext c) => Intenta(() => new { Nodo = e.AlLienzo(id, c.Request.Headers["X-Everest-Actor"] == "sherpa" ? "sherpa" : "user") }));
		app.MapGet("/api/encargo/{id}/fichero/{nombre}", (string id, string nombre, bool? descarga) =>
		{
			if (e.Fichero(id, nombre) is not { } f) return Results.NotFound();
			string tipo = Path.GetExtension(f) switch { ".html" => "text/html; charset=utf-8", ".json" => "application/json; charset=utf-8", _ => "application/octet-stream" };
			return Results.File(f, tipo, tipo.StartsWith("application/octet") || descarga == true ? nombre : null);
		});
		app.MapPost("/api/grasshopper/leer", (JsonElement c) => Intenta(() => e.Pide("rhino.gh_leer", c)));
	}

	private static IResult Intenta(Func<object> f)
	{
		try
		{
			return Results.Ok(f());
		}
		catch (Exception ex)
		{
			return Results.BadRequest(new { error = ex.Message });
		}
	}
}
