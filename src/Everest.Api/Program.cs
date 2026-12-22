using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using System.Threading.Tasks;
using Everest.Api;
using Everest.Core;
using Everest.Geometry;
using Everest.Gpu;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Trace = Everest.Core.Trace;

public class Program
{
	private static async Task Main(string[] args)
	{
		Portable.Init();
		string port = args.SkipWhile((string a) => a != "--port").Skip(1).FirstOrDefault() ?? "5199";
		if (args.Contains("--conectar-sherpa"))
		{
			foreach (string item in Portable.ConnectSherpa())
			{
				Console.WriteLine("OK  " + item);
			}
			Console.WriteLine("Sherpa conectado. Cierra la app de Claude del todo (también desde la bandeja) y vuelve a abrirla.");
			return;
		}
		if (!args.Contains("--no-browser") && OperatingSystem.IsWindows())
		{
			try
			{
				using HttpClient http = new HttpClient
				{
					Timeout = TimeSpan.FromSeconds(1.5)
				};
				if ((await http.GetAsync("http://127.0.0.1:" + port + "/api/engine")).IsSuccessStatusCode)
				{
					Process.Start(new ProcessStartInfo("http://127.0.0.1:" + port)
					{
						UseShellExecute = true
					});
					return;
				}
			}
			catch
			{
			}
		}
		string text = args.SkipWhile((string a) => a != "--project").Skip(1).FirstOrDefault();
		if (text == null)
		{
			string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.Personal, Environment.SpecialFolderOption.Create);
			text = Path.Combine((folderPath != null && folderPath.Length > 0) ? folderPath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Everest", "proyecto");
		}
		string projectDir = text;
		WebApplicationBuilder webApplicationBuilder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
		{
			Args = args,
			ContentRootPath = Portable.Home,
			WebRootPath = Path.Combine(Portable.Home, "wwwroot")
		});
		webApplicationBuilder.WebHost.UseUrls("http://127.0.0.1:" + port);
		webApplicationBuilder.Logging.SetMinimumLevel(LogLevel.Warning);
		webApplicationBuilder.WebHost.ConfigureKestrel((KestrelServerOptions k) =>
		{
			k.Limits.MaxRequestBodySize = 1000000000L;
		});
		webApplicationBuilder.Services.Configure((FormOptions f) =>
		{
			f.MultipartBodyLengthLimit = 1000000000L;
		});
		webApplicationBuilder.Services.ConfigureHttpJsonOptions((JsonOptions o) =>
		{
			o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
			o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
		});
		webApplicationBuilder.Services.AddSingleton((IServiceProvider _) => new EverestService(projectDir));
		webApplicationBuilder.Services.AddSingleton<Encargos>();
		WebApplication webApplication = webApplicationBuilder.Build();
		EverestService svc = webApplication.Services.GetRequiredService<EverestService>();
		Encargos encargos = webApplication.Services.GetRequiredService<Encargos>();
		if (Environment.GetEnvironmentVariable("EVEREST_GPU") != "0")
		{
			GradedLatticeNode.Gpu = GpuLattice.Create();
		}
		webApplication.UseDefaultFiles();
		webApplication.UseStaticFiles();
		webApplication.MapGet("/api/catalog", (() => svc.Registry.All.Select((NodeType t) => new
		{
			Id = t.Id,
			Label = t.Label,
			Category = t.Category,
			Description = NodeDocs.Description(t.Id, t.Description),
			Params = t.Params.Select((ParamDef p) => new
			{
				Name = p.Name,
				Label = p.Label,
				Kind = p.Kind.ToString().ToLowerInvariant(),
				Default = p.Default,
				Min = p.Min,
				Max = p.Max,
				Unit = Units.CanonicalUnit(p.Kind),
				Help = NodeDocs.Help(t.Id, p.Name, p.Help),
				DefaultText = p.DefaultText,
				Options = p.Options
			}),
			Group = t.DefaultGroup,
			Twin = svc.Registry.Twin(t.Id),
			Engine = svc.Registry.EngineOf(t.Id),
			Inputs = t.Inputs,
			Outputs = t.Outputs
		})));
		webApplication.MapGet("/api/meta", (() => new
		{
			Materials = Materials.All,
			Metrics = RequirementEngine.Metrics
		}));
		webApplication.MapGet("/api/state", (() => new
		{
			Revision = svc.Revision,
			Stopped = svc.Stopped,
			Project = Path.GetFileName(Path.GetFullPath(svc.Project.Folder).TrimEnd(Path.DirectorySeparatorChar)),
			Material = Materials.For(svc.Project.Graph),
			Requirements = RequirementEngine.Check(svc.Project.Graph, svc.Report),
			Graph = svc.Project.Graph,
			Process = svc.Project.Process,
			Report = svc.Report,
			Evaluating = svc.Evaluating,
			Progress = svc.Progress,
			Log = svc.Project.Log.TakeLast(200),
			CanUndo = svc.Project.CanUndo,
			CanRedo = svc.Project.CanRedo,
			Folder = svc.Project.Folder
		}));
		webApplication.MapPost("/api/ops", (async (HttpContext c, bool? wait) =>
		{
			_ = 1;
			try
			{
				using JsonDocument doc = await JsonDocument.ParseAsync(c.Request.Body);
				List<GraphOp> ops = ((doc.RootElement.ValueKind == JsonValueKind.Array) ? doc.RootElement : doc.RootElement.GetProperty("ops")).Deserialize<List<GraphOp>>(DesignGraph.Json) ?? new List<GraphOp>();
				IReadOnlyList<string> lines = svc.Apply(ops, Actor(c));
				EvalReport evalReport = ((wait != true) ? null : (await svc.WaitFor(svc.Revision, TimeSpan.FromSeconds(90L))));
				return Results.Ok(new
				{
					Revision = svc.Revision,
					Lines = lines,
					Report = evalReport,
					Requirements = (((object)evalReport == null) ? null : RequirementEngine.Check(svc.Project.Graph, evalReport)),
					Still_Evaluating = ((wait == true && (object)evalReport == null) ? svc.Progress : null)
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapPost("/api/undo", (async (HttpContext c, bool? wait) =>
		{
			try
			{
				string text2 = svc.Undo(Actor(c));
				string line = text2;
				EvalReport report = ((wait != true) ? null : (await svc.WaitFor(svc.Revision, TimeSpan.FromSeconds(90L))));
				return Results.Ok(new
				{
					Line = line,
					Report = report,
					Still_Evaluating = (svc.Evaluating ? svc.Progress : null)
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapPost("/api/redo", (async (HttpContext c, bool? wait) =>
		{
			try
			{
				string text2 = svc.Redo(Actor(c));
				string line = text2;
				EvalReport report = ((wait != true) ? null : (await svc.WaitFor(svc.Revision, TimeSpan.FromSeconds(90L))));
				return Results.Ok(new
				{
					Line = line,
					Report = report,
					Still_Evaluating = (svc.Evaluating ? svc.Progress : null)
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapPost("/api/process/{id}", ((HttpContext c, string id, StepUpdate body) =>
		{
			try
			{
				return Results.Ok(new
				{
					Line = svc.SetStep(id, body.Status, body.Note, Actor(c))
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/mesh/{node}", (async (string node, string? port, int? q, int? full, HttpContext httpContext) =>
		{
			if (q == 1)
			{
				(byte[], int, int)? tuple = await svc.ViewerMesh(node, port, full == 1);
				if (!tuple.HasValue)
				{
					return Results.NotFound();
				}
				(byte[], int, int) valueOrDefault = tuple.GetValueOrDefault();
				httpContext.Response.Headers["X-Triangles"] = valueOrDefault.Item2.ToString();
				httpContext.Response.Headers["X-Shown-Triangles"] = valueOrDefault.Item3.ToString();
				return Results.Bytes(valueOrDefault.Item1, "application/octet-stream");
			}
			byte[] array = await svc.Mesh(node, port);
			return (array != null) ? Results.Bytes(array, "application/octet-stream") : Results.NotFound();
		}));
		webApplication.MapGet("/api/engine", (() => svc.EngineStatus()));
		webApplication.MapGet("/api/sherpa/setup", (() => new
		{
			Mcp = Portable.McpExe(),
			Exists = File.Exists(Portable.McpExe()),
			Active = Portable.Active,
			Windows = OperatingSystem.IsWindows()
		}));
		webApplication.MapPost("/api/sherpa/connect", (() =>
		{
			try
			{
				return Results.Ok(new
				{
					Files = Portable.ConnectSherpa()
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/live/{node}", ((string node, HttpContext httpContext) =>
		{
			NodeProgress nodeProgress = NodeProgress.Of(node);
			string text2 = nodeProgress?.Live;
			if (text2 == null || !File.Exists(text2))
			{
				return Results.NoContent();
			}
			byte[] contents;
			try
			{
				contents = File.ReadAllBytes(text2);
			}
			catch (IOException)
			{
				return Results.NoContent();
			}
			if (TopologyNode.LiveGrid.TryGetValue(node, out (Vector3, float) value))
			{
				httpContext.Response.Headers["X-Origin"] = string.Join(",", new float[3]
				{
					value.Item1.X,
					value.Item1.Y,
					value.Item1.Z
				}.Select((float v) => v.ToString(CultureInfo.InvariantCulture)));
				httpContext.Response.Headers["X-H"] = value.Item2.ToString(CultureInfo.InvariantCulture);
			}
			httpContext.Response.Headers["X-Version"] = nodeProgress.Version.ToString();
			httpContext.Response.Headers["X-Text"] = Uri.EscapeDataString(nodeProgress.Text ?? "");
			return Results.Bytes(contents, "application/octet-stream");
		}));
		webApplication.MapGet("/api/activity", ((int? max) =>
		{
			TraceNow now = Trace.Now;
			return new
			{
				Now = (((object)now != null) ? new
				{
					Node = now.Node,
					Lib = now.Lib,
					Op = now.Op,
					Seconds = (DateTime.UtcNow - now.StartedUtc).TotalSeconds
				} : null),
				Running = Trace.Running.Select((TraceNow r) => new
				{
					Node = r.Node,
					Lib = r.Lib,
					Op = r.Op,
					Seconds = (DateTime.UtcNow - r.StartedUtc).TotalSeconds
				}),
				Evaluating = svc.Evaluating,
				Progress = svc.Progress,
				Log = Trace.Log(max ?? 80),
				Totals = from kv in Trace.Totals()
					select new
					{
						Lib = kv.Key,
						Ms = kv.Value.Ms,
						N = kv.Value.N
					} into t
					orderby t.Ms descending
					select t,
				Cores = Environment.ProcessorCount
			};
		}));
		webApplication.MapGet("/api/libraries", (async () =>
		{
			await Task.Run((Action)Libraries.RefreshEngineVersions);
			return new
			{
				Libraries = Libraries.All(),
				Cores = Environment.ProcessorCount,
				Os = RuntimeInformation.OSDescription
			};
		}));
		webApplication.MapPost("/api/stop", (() =>
		{
			svc.Stop();
			return Results.Ok();
		}));
		webApplication.MapPost("/api/resume", (() =>
		{
			svc.Resume();
			return Results.Ok();
		}));
		webApplication.MapGet("/api/formats/{node}", ((string node) => Results.Ok(new
		{
			Formats = svc.Formats(node)
		})));
		webApplication.MapGet("/api/field/{node}/info", ((string node) =>
		{
			SimField simField = svc.Field(node);
			return (simField == null) ? Results.NotFound() : Results.Ok(new
			{
				Fields = simField.Scalars.Select((KeyValuePair<string, float[]> kv) => new
				{
					Name = kv.Key,
					Kind = "escalar",
					Min = kv.Value.Min(),
					Max = kv.Value.Max()
				}).Concat(simField.Vectors.Select((KeyValuePair<string, Vector3[]> kv) => new
				{
					Name = kv.Key,
					Kind = "vector",
					Min = kv.Value.Min((Vector3 v) => v.Length()),
					Max = kv.Value.Max((Vector3 v) => v.Length())
				})),
				Points = simField.Points.Length,
				Triangles = simField.Tris.Length / 3
			});
		}));
		webApplication.MapGet("/api/field/{node}", ((string node, string? name, string? vector) =>
		{
			SimField simField = svc.Field(node);
			if (simField == null)
			{
				return Results.NotFound();
			}
			byte[] array = FieldBytes(simField, name, vector);
			return (array == null) ? Results.BadRequest(new
			{
				error = "No existe el campo «" + name + "»"
			}) : Results.Bytes(array, "application/octet-stream");
		}));
		webApplication.MapGet("/api/study/{node}/conditions", (async (string node) =>
		{
			object obj2 = await svc.StudyConditions(node);
			return (obj2 != null) ? Results.Ok(obj2) : Results.NotFound();
		}));
		webApplication.MapPost("/api/study/{node}/solve", (async (string node) =>
		{
			try
			{
				return Results.Ok(new
				{
					Signature = await svc.StudySolve(node)
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapPost("/api/study/{node}/mesh", (async (string node) =>
		{
			try
			{
				return Results.Text((await svc.StudyMesh(node)).GetRawText(), "application/json");
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/study/{node}/mesh/field", ((string node) =>
		{
			SimField simField = svc.ExtraField(node + ":malla");
			if (simField != null)
			{
				byte[] array = FieldBytes(simField, "calidad", null);
				if (array != null)
				{
					return Results.Bytes(array, "application/octet-stream");
				}
			}
			return Results.NotFound();
		}));
		webApplication.MapPost("/api/study/{node}/section", (async (string node, SectionRequest req) =>
		{
			try
			{
				SimField simField = await svc.StudySection(node, req.Name, req.Point, req.Normal);
				IResult result;
				if (simField != null)
				{
					byte[] array = FieldBytes(simField, req.Name, null);
					if (array != null)
					{
						result = Results.Bytes(array, "application/octet-stream");
						goto IL_00db;
					}
				}
				result = Results.NotFound();
				goto IL_00db;
				IL_00db:
				return result;
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/study/{node}/report", ((string node) =>
		{
			string text2 = svc.StudyReportJson(node);
			return (text2 == null) ? Results.NotFound() : Results.Text(text2, "application/json");
		}));
		webApplication.MapGet("/api/openfoam", (() =>
		{
			try
			{
				return Results.Text(Engine.Shared.Call("cfd.info", new Dictionary<string, object>()).GetRawText(), "application/json");
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		Explorer explorer = new Explorer(svc);
		webApplication.MapGet("/api/explore", (() => Results.Ok(explorer.State())));
		webApplication.MapPost("/api/explore", ((ExploreRequest req) =>
		{
			try
			{
				return Results.Ok(explorer.Start(req.Sweeps.Select((ExploreSweep s) => new Explorer.Sweep(s.Node, s.Param, s.Values)).ToList(), req.Show));
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapPost("/api/explore/stop", (() =>
		{
			explorer.Stop();
			return Results.Ok(explorer.State());
		}));
		webApplication.MapPost("/api/explore/apply/{i:int}", ((int i, HttpContext c) =>
		{
			try
			{
				return Results.Ok(new
				{
					Lines = svc.Apply(explorer.Apply(i), Actor(c))
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/explore/mesh/{i:int}/{node}", ((int i, string node) =>
		{
			byte[] array = explorer.Mesh(i, node);
			return (array == null) ? Results.NotFound() : Results.Bytes(array, "application/octet-stream");
		}));
		EncargosApi.Map(webApplication, encargos);
		webApplication.MapPost("/api/benchmark", (async () =>
		{
			try
			{
				return Results.Ok(await Benchmark.Run(svc));
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/benchmark", (() => Results.Ok(new
		{
			Hardware = Benchmark.Hardware(),
			History = Benchmark.History().ToList(),
			Folder = Benchmark.Folder
		})));
		webApplication.MapPost("/api/verify", (async () =>
		{
			try
			{
				return Results.Ok(await Verification.Run(svc));
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/build/{node}", ((string node) =>
		{
			object obj2 = svc.BuildInfo(node);
			return (obj2 == null) ? Results.NotFound() : Results.Ok(obj2);
		}));
		webApplication.MapGet("/api/layer/{node}", ((string node, int? i) =>
		{
			object obj2 = svc.Layer(node, i.GetValueOrDefault());
			return (obj2 == null) ? Results.NotFound() : Results.Ok(obj2);
		}));
		webApplication.MapGet("/api/upstream/{node}", ((string node) => Results.Ok(new
		{
			Node = svc.Upstream(node)
		})));
		webApplication.MapPost("/api/upload", (async (HttpRequest req) =>
		{
			_ = 2;
			try
			{
				IFormCollection formCollection = await req.ReadFormAsync();
				List<string> paths = new List<string>();
				foreach (IFormFile file in formCollection.Files)
				{
					await using Stream s = file.OpenReadStream();
					List<string> list = paths;
					list.Add(await svc.SaveUpload(file.FileName, s));
				}
				return Results.Ok(new
				{
					Paths = paths
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		})).DisableAntiforgery();
		webApplication.MapPost("/api/export/{node}", (async (string node, string? format, string? port, double? layer) =>
		{
			try
			{
				string text2 = await svc.Export(node, format ?? "stl", port ?? "out", layer ?? 0.04);
				return (text2 != null) ? Results.Ok(new
				{
					Path = text2
				}) : Results.NotFound(new
				{
					error = "'" + node + "' no tiene resultado"
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/projects", (() => new
		{
			Root = svc.Root,
			Projects = svc.ListProjects(),
			Examples = svc.ListExamples()
		}));
		webApplication.MapPost("/api/projects/{action}", ((string action, ProjectName body) =>
		{
			try
			{
				return Results.Ok(new
				{
					Line = action switch
					{
						"new" => svc.NewProject(body.Name), 
						"open" => svc.OpenProject(body.Name), 
						"save_as" => svc.SaveAs(body.Name), 
						"example" => svc.OpenExample(body.Name), 
						_ => throw new ArgumentException("Acción desconocida «" + action + "»"), 
					}
				});
			}
			catch (Exception ex)
			{
				return Fail(ex);
			}
		}));
		webApplication.MapGet("/api/events", async (HttpContext c) =>
		{
			c.Response.Headers.ContentType = "text/event-stream";
			c.Response.Headers.CacheControl = "no-cache";
			Channel<long> ch = Channel.CreateBounded<long>(new BoundedChannelOptions(1)
			{
				FullMode = BoundedChannelFullMode.DropOldest
			});
			svc.Changed += On;
			try
			{
				await c.Response.WriteAsync($"data: {svc.Revision}\n\n");
				await c.Response.Body.FlushAsync();
				while (!c.RequestAborted.IsCancellationRequested)
				{
					long value = await ch.Reader.ReadAsync(c.RequestAborted);
					await c.Response.WriteAsync($"data: {value}\n\n");
					await c.Response.Body.FlushAsync();
				}
			}
			catch (OperationCanceledException)
			{
			}
			finally
			{
				svc.Changed -= On;
			}
			void On(long rev)
			{
				ch.Writer.TryWrite(rev);
			}
		});
		webApplication.MapFallbackToFile("index.html");
		Console.WriteLine("EVEREST en http://127.0.0.1:" + port + "  ·  proyecto: " + projectDir);
		if (!args.Contains("--no-browser") && OperatingSystem.IsWindows())
		{
			webApplication.Lifetime.ApplicationStarted.Register(() =>
			{
				Process.Start(new ProcessStartInfo("http://127.0.0.1:" + port)
				{
					UseShellExecute = true
				});
			});
		}
		webApplication.Run();
		static string Actor(HttpContext c)
		{
			if (!(c.Request.Headers["X-Everest-Actor"].FirstOrDefault() == "sherpa"))
			{
				return "user";
			}
			return "sherpa";
		}
		static IResult Fail(Exception ex)
		{
			return Results.BadRequest(new
			{
				error = ex.Message
			});
		}
		static byte[]? FieldBytes(SimField f, string? name, string? vector)
		{
			if (name == null)
			{
				name = (f.Scalars.ContainsKey("von_mises") ? "von_mises" : f.Names.First());
			}
			Vector3[] array = null;
			string text2 = (name.Contains('@') ? name.Substring(name.IndexOf('@')) : "");
			float[] source;
			if (f.Scalars.TryGetValue(name, out float[] value))
			{
				source = value;
				array = ((vector != null) ? f.Vectors.GetValueOrDefault(vector) : (f.Vectors.GetValueOrDefault("u" + text2) ?? f.Vectors.GetValueOrDefault("u")));
			}
			else
			{
				if (!f.Vectors.TryGetValue(name, out Vector3[] value2))
				{
					return null;
				}
				source = value2.Select((Vector3 v) => v.Length()).ToArray();
				array = value2;
			}
			int num = f.Points.Length;
			int num2 = f.Tris.Length / 3;
			byte[] array2 = new byte[12 + num * 12 + num2 * 12 + num * 4 + ((array != null) ? (num * 12) : 0)];
			Span<byte> span = array2.AsSpan();
			BitConverter.TryWriteBytes(span.Slice(0), (uint)num);
			BitConverter.TryWriteBytes(span.Slice(4), (uint)num2);
			BitConverter.TryWriteBytes(span.Slice(8), (array != null) ? 1u : 0u);
			Span<float> span2 = MemoryMarshal.Cast<byte, float>(span.Slice(12, num * 12));
			for (int num3 = 0; num3 < num; num3++)
			{
				span2[3 * num3] = f.Points[num3].X;
				span2[3 * num3 + 1] = f.Points[num3].Y;
				span2[3 * num3 + 2] = f.Points[num3].Z;
			}
			Span<uint> span3 = MemoryMarshal.Cast<byte, uint>(span.Slice(12 + num * 12, num2 * 12));
			for (int num4 = 0; num4 < f.Tris.Length; num4++)
			{
				span3[num4] = (uint)f.Tris[num4];
			}
			Span<float> destination = MemoryMarshal.Cast<byte, float>(span.Slice(12 + num * 12 + num2 * 12, num * 4));
			source.CopyTo(destination);
			if (array != null)
			{
				Span<float> span4 = MemoryMarshal.Cast<byte, float>(span.Slice(12 + num * 12 + num2 * 12 + num * 4, num * 12));
				for (int num5 = 0; num5 < num; num5++)
				{
					span4[3 * num5] = array[num5].X;
					span4[3 * num5 + 1] = array[num5].Y;
					span4[3 * num5 + 2] = array[num5].Z;
				}
			}
			return array2;
		}
	}
}

internal record ProjectName(string Name);
