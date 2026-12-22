using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Everest.Core;
using Everest.Geometry;
using Everest.Gpu;
using Trace = Everest.Core.Trace;

namespace Everest.Api;

public static class Benchmark
{
	public sealed record Case(string Name, string Library, double Seconds, string Detail, string? Error = null);

	public static string Folder
	{
		get
		{
			string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
			return Path.Combine((folderPath != null && folderPath.Length > 0) ? folderPath : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "EVEREST", "rendimiento");
		}
	}

	public static object Hardware()
	{
		return new
		{
			Cpu = CpuName(),
			Cores = Environment.ProcessorCount,
			RamGb = Math.Round((double)GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0, 1),
			Os = RuntimeInformation.OSDescription,
			Runtime = RuntimeInformation.FrameworkDescription,
			Gpus = GpuLattice.Devices(),
			GpuInUse = ((GradedLatticeNode.Gpu is GpuLattice gpuLattice) ? gpuLattice.Device : null),
			ParallelNodes = Evaluator.MaxParallel
		};
	}

	private static string CpuName()
	{
		try
		{
			if (OperatingSystem.IsWindows())
			{
				return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "?";
			}
			if (File.Exists("/proc/cpuinfo"))
			{
				string? text = File.ReadLines("/proc/cpuinfo").FirstOrDefault((string l) => l.StartsWith("model name"));
				return ((text != null) ? text.Split(':', 2)[1].Trim() : null) ?? "?";
			}
		}
		catch
		{
		}
		return RuntimeInformation.ProcessArchitecture.ToString();
	}

	public static async Task<object> Run(EverestService svc)
	{
		return await Task.Run((Func<object>)(() =>
		{
			List<Case> cases;
			NodeRegistry reg;
			Dictionary<string, string> settings;
			using (Trace.Begin(null, "prueba de rendimiento"))
			{
				cases = new List<Case>();
				reg = svc.Registry;
				settings = new Dictionary<string, string>
				{
					["voxel_mm"] = "0.3",
					["material"] = "ti64"
				};
				Time("Booleanas y offset de vóxeles (0,3 mm)", "PicoGK", (DesignGraph g) =>
				{
					Add(g, new GraphOp[7]
					{
						Node("geo.box", "a", null, new (string, object)[3]
						{
							("sx", 60),
							("sy", 60),
							("sz", 60)
						}),
						Node("geo.sphere", "b", null, new (string, object)[2]
						{
							("d", 70),
							("z", 30)
						}),
						Node("geo.subtract", "c", null, Array.Empty<(string, object)>()),
						new ConnectOp("a", "c", "a"),
						new ConnectOp("b", "c", "b"),
						Node("geo.shell", "d", null, new (string, object)[1] { ("t", 2) }),
						new ConnectOp("c", "d", "in")
					});
					return "d";
				});
				IGradedEvaluator gpu = GradedLatticeNode.Gpu;
				GradedLatticeNode.Gpu = null;
				try
				{
					Time("Lattice graduado 50 mm en la CPU (todos los núcleos)", "EVEREST + PicoGK", LatticeGraph);
				}
				finally
				{
					GradedLatticeNode.Gpu = gpu;
				}
				if (gpu != null)
				{
					Time("Lattice graduado 50 mm en la GPU", "ILGPU + PicoGK", LatticeGraph);
				}
				else
				{
					cases.Add(new Case("Lattice graduado 50 mm en la GPU", "ILGPU", 0.0, "No hay GPU CUDA u OpenCL: se usa la CPU"));
				}
				settings["voxel_mm"] = "0.5";
				Time("Estudio estático, hexaedros (≈28 000)", "scikit-fem + PARDISO", (DesignGraph g) =>
				{
					string value = JsonSerializer.Serialize(new object[2]
					{
						new
						{
							id = "a",
							name = "Raíz",
							kind = "fijo",
							seeds = new double[1][] { new double[3] { -60.0, 0.0, 10.0 } }
						},
						new
						{
							id = "b",
							name = "Punta",
							kind = "fuerza",
							seeds = new double[1][] { new double[3] { 60.0, 0.0, 10.0 } },
							vector = new double[3] { 0.0, 0.0, -500.0 }
						}
					});
					Add(g, new GraphOp[3]
					{
						Node("geo.box", "a", null, new (string, object)[3]
						{
							("sx", 120),
							("sy", 20),
							("sz", 20)
						}),
						Node("sim.study", "s", new Dictionary<string, object> { ["conditions"] = value }, new (string, object)[2]
						{
							("h", 1.2),
							("auto", 1)
						}),
						new ConnectOp("a", "s", "part")
					});
					return "s";
				});
				Time("Optimización topológica (8 000 celdas, 15 iteraciones)", "NumPy/SciPy + PARDISO", (DesignGraph g) =>
				{
					string value = JsonSerializer.Serialize(new object[2]
					{
						new
						{
							id = "a",
							name = "Raíz",
							kind = "fijo",
							seeds = new double[1][] { new double[3] { -40.0, 0.0, 15.0 } }
						},
						new
						{
							id = "b",
							name = "Punta",
							kind = "fuerza",
							seeds = new double[1][] { new double[3] { 40.0, 0.0, 15.0 } },
							vector = new double[3] { 0.0, 0.0, -1000.0 }
						}
					});
					Add(g, new GraphOp[6]
					{
						Node("geo.box", "a", null, new (string, object)[3]
						{
							("sx", 80),
							("sy", 20),
							("sz", 30)
						}),
						Node("sim.study", "s", new Dictionary<string, object> { ["conditions"] = value }, new (string, object)[2]
						{
							("h", 3),
							("auto", 1)
						}),
						new ConnectOp("a", "s", "part"),
						Node("opt.topology", "o", null, new (string, object)[2]
						{
							("cells", 8000),
							("iterations", 15)
						}),
						new ConnectOp("a", "o", "design"),
						new ConnectOp("s", "o", "study", "study")
					});
					return "o";
				});
				var anon = new
				{
					Date = DateTime.Now,
					Version = typeof(Benchmark).Assembly.GetName().Version?.ToString(),
					Hardware = Hardware(),
					Cases = cases,
					Total = Math.Round(cases.Sum((Case c) => c.Seconds), 1)
				};
				try
				{
					Directory.CreateDirectory(Folder);
					File.WriteAllText(Path.Combine(Folder, $"rendimiento-{DateTime.Now:yyyyMMdd-HHmmss}.json"), JsonSerializer.Serialize(anon, new JsonSerializerOptions
					{
						WriteIndented = true,
						PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
					}));
				}
				catch
				{
				}
				return anon;
			}
			void Add(DesignGraph g, params GraphOp[] ops)
			{
				for (int i = 0; i < ops.Length; i++)
				{
					ops[i].Apply(g, reg);
				}
			}
			string LatticeGraph(DesignGraph g)
			{
				Add(g, new GraphOp[3]
				{
					Node("geo.box", "a", null, new (string, object)[3]
					{
						("sx", 50),
						("sy", 50),
						("sz", 50)
					}),
					Node("lat.graded", "l", new Dictionary<string, object>
					{
						["type_a"] = "gyroid",
						["type_b"] = "diamond",
						["blend"] = "z",
						["cell_by"] = "z"
					}, new (string, object)[9]
					{
						("blend_a", 20),
						("blend_b", 30),
						("cell", 6),
						("cell1", 10),
						("cell_a", 0),
						("cell_b", 50),
						("t0", 0.6),
						("t1", 0.6),
						("checks", 0)
					}),
					new ConnectOp("a", "l", "in")
				});
				return "l";
			}
			void Time(string name, string lib, Func<DesignGraph, string> build)
			{
				DesignGraph designGraph = new DesignGraph();
				foreach (var (key, value) in settings)
				{
					designGraph.Settings[key] = value;
				}
				Stopwatch stopwatch = Stopwatch.StartNew();
				try
				{
					string node = build(designGraph);
					EvalReport evalReport = new Evaluator(reg).Evaluate(designGraph, new EvalContext(designGraph.Settings, svc.Kernel), 1L);
					stopwatch.Stop();
					NodeResult nodeResult = evalReport.For(node);
					string detail = string.Join(", ", from kv in nodeResult.Metrics.Take(4)
						select $"{kv.Key} {kv.Value:0.###}");
					cases.Add(new Case(name, lib, Math.Round(stopwatch.Elapsed.TotalSeconds, 2), detail, (nodeResult.Status == NodeStatus.Error) ? nodeResult.Error : null));
				}
				catch (Exception ex)
				{
					cases.Add(new Case(name, lib, Math.Round(stopwatch.Elapsed.TotalSeconds, 2), "", ex.Message));
				}
			}
		}));
		static AddNodeOp Node(string type, string id, Dictionary<string, object>? texts, params (string, object)[] p)
		{
			Dictionary<string, JsonElement> dictionary = p.ToDictionary(((string, object) x) => x.Item1, ((string, object) x) => JsonSerializer.SerializeToElement(x.Item2));
			if (texts != null)
			{
				foreach (var (key, value) in texts)
				{
					dictionary[key] = JsonSerializer.SerializeToElement(value);
				}
			}
			return new AddNodeOp(type, id, null, dictionary);
		}
	}

	public static IEnumerable<object> History()
	{
		if (!Directory.Exists(Folder))
		{
			yield break;
		}
		foreach (string item in (from x in Directory.GetFiles(Folder, "rendimiento-*.json")
			orderby x descending
			select x).Take(10))
		{
			JsonElement jsonElement;
			try
			{
				jsonElement = JsonDocument.Parse(File.ReadAllText(item)).RootElement.Clone();
			}
			catch
			{
				continue;
			}
			yield return jsonElement;
		}
	}
}
