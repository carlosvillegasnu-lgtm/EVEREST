using Everest.Core;
using Everest.Geometry;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Everest.Api;

/// <summary>One open project: applies edits, evaluates in the background, keeps the last report and notifies listeners.</summary>
public sealed class EverestService : IDisposable
{
	private readonly object _gate = new object();

	private readonly GeometryThread _geo = new GeometryThread();

	private readonly GeometryKernel _kernel = new GeometryKernel();

	private readonly Evaluator _evaluator;

	private readonly Evaluator _preview;

	private readonly Channel<long> _queue = Channel.CreateUnbounded<long>();

	private readonly Dictionary<string, byte[]> _meshes = new Dictionary<string, byte[]>();

	private readonly List<TaskCompletionSource<EvalReport>> _waiters = new List<TaskCompletionSource<EvalReport>>();

	private string? _voxel;

	private long _epoch;

	private CancellationTokenSource _cancel = new CancellationTokenSource();

	private CancellationTokenSource _supersede = new CancellationTokenSource();

	private string? _lastSig;

	private DateTime _startedUtc;

	private bool _unfinished;

	private readonly Dictionary<object, TriSurface> _surfaces = new Dictionary<object, TriSurface>(ReferenceEqualityComparer.Instance);

	private readonly Dictionary<string, SimField> _extraFields = new Dictionary<string, SimField>();

	private double _lastCost;

	private readonly Dictionary<string, (byte[] bytes, int triangles, int shown)> _views = new Dictionary<string, (byte[], int, int)>();

	public object Gate => _gate;

	public GeometryKernel Kernel => _kernel;


    public NodeRegistry Registry { get; } = new();

    public Project Project { get; private set; }

    /// <summary>Folder that holds all projects (parent of the open one).</summary>
    public string Root { get; }

    public long Revision => _epoch + Project.Revision;

    public EvalReport? Report { get; private set; }

    public bool Evaluating { get; private set; }

    public EvalProgress? Progress { get; private set; }


    /// <summary>True after the Stop button: nothing is computed until the next edit or Recalcular.</summary>
    public bool Stopped { get; private set; }

	public bool PreviewEnabled { get; set; } = true;

	public event Action<long>? Changed;

	public EverestService(string projectFolder)
	{
		GeometryNodes.Register(Registry);
		_evaluator = new Evaluator(Registry)
		{
			Store = new ResultStore(_kernel)
		};
		_preview = new Evaluator(Registry, 8);
		Project = new Project(projectFolder, Registry);
		_kernel.WorkDir = Path.Combine(Project.Folder, ".everest");
		Task.Run((Action)_kernel.CleanWork);
		ProjectPaths.Dir = Project.Folder;
		Root = Path.GetDirectoryName(Path.GetFullPath(projectFolder));
		Task.Run((Func<Task?>)Worker);
		Task.Run((Func<Task?>)WatchFiles);
		_queue.Writer.TryWrite(Project.Revision);
	}


    /// <summary>Re-evaluates when a file used by an import node changes on disk (e.g. re-exported from Rhino).</summary>
    async Task WatchFiles()
    {
        var seen = new Dictionary<string, DateTime>();
        while (true)
        {
            await Task.Delay(1500);
            List<string> paths;
            lock (_gate) paths = Project.Graph.Nodes.SelectMany(n => n.Texts?.Values.AsEnumerable() ?? []).Where(File.Exists).Distinct().ToList();
            bool changed = false;
            foreach (var p in paths)
            {
                var t = File.GetLastWriteTimeUtc(p);
                if (seen.TryGetValue(p, out var old) && old != t) changed = true;
                seen[p] = t;
            }
            if (changed) { _queue.Writer.TryWrite(Revision); Changed?.Invoke(Revision); }
        }
    }


    public IReadOnlyList<string> Apply(IReadOnlyList<GraphOp> ops, string actor) => Mutate(() => Project.Apply(ops, actor));

    public string Undo(string actor) => Mutate(() => Project.Undo(actor));

    public string Redo(string actor) => Mutate(() => Project.Redo(actor));

    public string SetStep(string id, StepStatus s, string? note, string actor) => Mutate(() => Project.SetStep(id, s, note, actor));

	public void Stop()
	{
		lock (_gate)
		{
			Stopped = true;
			_cancel.Cancel();
		}
		_evaluator.CancelAll();
	}


    /// <summary>Evaluates again after a Stop.</summary>
    public void Resume()
    {
        lock (_gate) Stopped = false;
        _queue.Writer.TryWrite(Revision);
        Changed?.Invoke(Revision);
    }

	private T Mutate<T>(Func<T> f)
	{
		Stopped = false;
		T result;
		lock (_gate)
		{
			result = f();
		}
		_supersede.Cancel();
		_queue.Writer.TryWrite(Revision);
		Changed?.Invoke(Revision);
		return result;
	}

	public static string SafeName(string name)
	{
		string text = name.Trim();
		bool flag = text.Length == 0 || text.Length > 80 || text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
		if (!flag)
		{
			bool flag2 = ((text == "." || text == "..") ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentException("Nombre de proyecto no válido");
		}
		return text;
	}


    public IEnumerable<object> ListProjects()
    {
        if (!Directory.Exists(Root)) return [];
        return new DirectoryInfo(Root).GetDirectories()
            .Where(d => File.Exists(Path.Combine(d.FullName, "graph.json")))
            .Select(d => new { Name = d.Name, Modified = File.GetLastWriteTimeUtc(Path.Combine(d.FullName, "graph.json")), Current = d.FullName == Path.GetFullPath(Project.Folder) })
            .OrderByDescending(x => x.Modified).Cast<object>().ToList();
    }


    public string NewProject(string name)
    {
        var dir = Path.Combine(Root, SafeName(name));
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new ArgumentException($"Ya existe un proyecto «{name}»");
        new Project(dir, Registry).Save();
        Switch(dir);
        return $"Proyecto nuevo «{name}»";
    }


    public string OpenProject(string name)
    {
        var dir = Path.Combine(Root, SafeName(name));
        if (!File.Exists(Path.Combine(dir, "graph.json"))) throw new ArgumentException($"No existe el proyecto «{name}»");
        Switch(dir);
        return $"Abre «{name}»";
    }

	public static string? ExamplesDir()
	{
		DirectoryInfo directoryInfo = new DirectoryInfo(Portable.Home);
		int num = 0;
		while (directoryInfo != null && num < 6)
		{
			string text = Path.Combine(directoryInfo.FullName, "ejemplos");
			if (Directory.Exists(text) && Directory.EnumerateDirectories(text).Any((string x) => File.Exists(Path.Combine(x, "graph.json"))))
			{
				return text;
			}
			num++;
			directoryInfo = directoryInfo.Parent;
		}
		return null;
	}


    public IEnumerable<object> ListExamples()
    {
        var dir = ExamplesDir();
        if (dir is null) return [];
        return new DirectoryInfo(dir).GetDirectories().Where(x => File.Exists(Path.Combine(x.FullName, "graph.json"))).OrderBy(x => x.Name)
            .Select(x => new { Name = x.Name, About = File.Exists(Path.Combine(x.FullName, "LEEME.txt")) ? File.ReadAllText(Path.Combine(x.FullName, "LEEME.txt")).Trim() : "" })
            .Cast<object>().ToList();
    }


    /// <summary>Copies an example into the projects folder (never edits the original) and opens the copy.</summary>
    public string OpenExample(string name)
    {
        var src = Path.Combine(ExamplesDir() ?? throw new ArgumentException("No hay ejemplos instalados"), SafeName(name));
        if (!File.Exists(Path.Combine(src, "graph.json"))) throw new ArgumentException($"No existe el ejemplo «{name}»");
        var target = name; int k = 2;
        while (Directory.Exists(Path.Combine(Root, target))) target = $"{name} ({k++})";
        var dst = Path.Combine(Root, target);
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, f);
            if (rel.StartsWith(".everest")) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dst, rel))!);
            File.Copy(f, Path.Combine(dst, rel));
        }
        Switch(dst);
        return $"Abre el ejemplo «{name}» como «{target}»";
    }


    public string SaveAs(string name)
    {
        var dir = Path.Combine(Root, SafeName(name));
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new ArgumentException($"Ya existe un proyecto «{name}»");
        Directory.CreateDirectory(dir);
        lock (_gate)
            foreach (var f in new[] { "graph.json", "process.json", "registro.jsonl" })
            {
                var src = Path.Combine(Project.Folder, f);
                if (File.Exists(src)) File.Copy(src, Path.Combine(dir, f));
            }
        Switch(dir);
        return $"Guardado como «{name}»";
    }

	private void Switch(string dir)
	{
		lock (_gate)
		{
			_cancel.Cancel();
			_epoch = Revision + 1;
			Project = new Project(dir, Registry);
			_kernel.WorkDir = Path.Combine(Project.Folder, ".everest");
			Task.Run((Action)_kernel.CleanWork);
			ProjectPaths.Dir = Project.Folder;
			Report = null;
		}
		_geo.Run(() =>
		{
			_evaluator.Clear();
			_preview.Clear();
			return 0;
		}).Wait();
		lock (_meshes)
		{
			_meshes.Clear();
		}
		lock (_views)
		{
			_views.Clear();
		}
		_queue.Writer.TryWrite(Revision);
		Changed?.Invoke(Revision);
	}


    /// <summary>Waits until the evaluation of <paramref name="revision"/> (or a later one) is done.</summary>
    /// <summary>Waits up to <paramref name="timeout"/>; returns null if the evaluation is still running.</summary>
    public async Task<EvalReport?> WaitFor(long revision, TimeSpan timeout)
    {
        var t = WaitFor(revision);
        return await Task.WhenAny(t, Task.Delay(timeout)) == t ? await t : null;
    }


    public Task<EvalReport> WaitFor(long revision)
    {
        lock (_gate)
        {
            if (Report is { } r && r.Revision >= revision && !Evaluating) return Task.FromResult(r);
            if (revision > Revision) revision = Revision;
            var tcs = new TaskCompletionSource<EvalReport>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(tcs);
            return tcs.Task;
        }
    }

	private static string Signature(DesignGraph g)
	{
		return JsonSerializer.Serialize(new
		{
			N = g.Nodes.Select((NodeInstance n) =>
			{
				string id = n.Id;
				string type = n.Type;
				IOrderedEnumerable<KeyValuePair<string, double>> p = n.Params.OrderBy((KeyValuePair<string, double> keyValuePair) => keyValuePair.Key);
				Dictionary<string, string>? texts = n.Texts;
				return new
				{
					Id = id,
					Type = type,
					P = p,
					T = ((texts != null) ? texts.OrderBy((KeyValuePair<string, string> t) => t.Key) : null)
				};
			}),
			L = g.Links.Select((Link l) => $"{l.FromNode}.{l.FromPort}>{l.ToNode}.{l.ToPort}").Order(),
			S = g.Settings.OrderBy((KeyValuePair<string, string> k) => k.Key)
		});
	}

	private async Task Worker()
	{
		await foreach (long item2 in _queue.Reader.ReadAllAsync())
		{
			_ = item2;
			long item;
			while (_queue.Reader.TryRead(out item))
			{
			}
			if (Stopped)
			{
				continue;
			}
			DesignGraph graph;
			long rev;
			CancellationToken token;
			CancellationToken edited;
			lock (_gate)
			{
				graph = Project.Graph.Clone();
				rev = Revision;
				Evaluating = true;
				_cancel = new CancellationTokenSource();
				token = _cancel.Token;
				_supersede = new CancellationTokenSource();
				edited = _supersede.Token;
			}
			Changed?.Invoke(rev);
			string text = Signature(graph);
			bool flag = text == _lastSig;
			DateTime started = ((flag && _unfinished) ? _startedUtc : DateTime.UtcNow);
			string lastSig = text;
			DateTime startedUtc = started;
			_lastSig = lastSig;
			_startedUtc = startedUtc;
			_unfinished = true;
			EvalReport evalReport;
			try
			{
				if (!flag && PreviewWanted(graph))
				{
					EvalReport report = await _geo.Run(() =>
					{
						Dictionary<string, string> dictionary = new Dictionary<string, string>(graph.Settings) { ["voxel_mm"] = PreviewVoxel(graph.Settings["voxel_mm"]) };
						DesignGraph designGraph = graph.Clone();
						designGraph.Settings.Clear();
						foreach (KeyValuePair<string, string> item3 in dictionary)
						{
							designGraph.Settings[item3.Key] = item3.Value;
						}
						return _preview.Evaluate(designGraph, new EvalContext(designGraph.Settings, _kernel), rev, (int i, int n, string node) =>
						{
							Progress = new EvalProgress(rev, i, n, node, started)
							{
								Preview = true
							};
							Changed?.Invoke(rev);
						}, token, preview: true, edited);
					});
					lock (_gate)
					{
						Report = report;
					}
					Changed?.Invoke(rev);
				}
				evalReport = await _geo.Run(() =>
				{
					string text2 = graph.Settings["voxel_mm"];
					if (_voxel != null && _voxel != text2)
					{
						_evaluator.Clear();
						_preview.Clear();
						lock (_meshes)
						{
							_meshes.Clear();
						}
						lock (_views)
						{
							_views.Clear();
						}
					}
					_voxel = text2;
					return _evaluator.Evaluate(graph, new EvalContext(graph.Settings, _kernel), rev, (int i, int n, string node) =>
					{
						Progress = new EvalProgress(rev, i, n, node, started);
						Changed?.Invoke(rev);
					}, token, preview: false, edited, (EvalReport rep) =>
					{
						lock (_gate)
						{
							Report = rep;
						}
						Changed?.Invoke(rev);
					});
				});
			}
			catch (OperationCanceledException)
			{
				Progress = null;
				if (!Stopped)
				{
					continue;
				}
				List<TaskCompletionSource<EvalReport>> list;
				lock (_gate)
				{
					Evaluating = false;
					list = _waiters.ToList();
					_waiters.Clear();
				}
				foreach (TaskCompletionSource<EvalReport> item4 in list)
				{
					EvalReport report2 = Report;
					if ((object)report2 != null)
					{
						item4.TrySetResult(report2);
					}
					else
					{
						item4.TrySetCanceled();
					}
				}
				Changed?.Invoke(rev);
				continue;
			}
			catch (Exception ex2)
			{
				evalReport = new EvalReport(rev, Lista.De<NodeResult>(new NodeResult("*", "", NodeStatus.Error, 0.0, new Dictionary<string, double>(), ex2.Message)), 0.0);
			}
			_unfinished = false;
			_lastCost = evalReport.Nodes.Sum((NodeResult n) => n.Ms);
			List<TaskCompletionSource<EvalReport>> list2;
			lock (_gate)
			{
				Report = evalReport;
				Progress = null;
				Evaluating = _queue.Reader.Count > 0;
				list2 = (Evaluating ? new List<TaskCompletionSource<EvalReport>>() : _waiters.ToList());
				if (!Evaluating)
				{
					_waiters.Clear();
				}
			}
			foreach (TaskCompletionSource<EvalReport> item5 in list2)
			{
				item5.SetResult(evalReport);
			}
			Changed?.Invoke(rev);
		}
	}

	private object? InputValue(string node, string port)
	{
		Link link;
		NodeResult nodeResult;
		lock (_gate)
		{
			link = Project.Graph.Links.FirstOrDefault((Link x) => x.ToNode == node && x.ToPort == port);
			nodeResult = (((object)link == null) ? null : Report?.For(link.FromNode));
		}
		bool flag = (object)link == null || (object)nodeResult == null;
		if (!flag)
		{
			NodeStatus status = nodeResult.Status;
			bool flag2 = (uint)status <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return null;
		}
		if (!Outputs(nodeResult.Key, out NodeOutputs o))
		{
			return null;
		}
		return o.Values.GetValueOrDefault(link.FromPort);
	}

	public async Task<object?> StudyConditions(string node)
	{
		NodeInstance nodeInstance;
		lock (_gate)
		{
			nodeInstance = Project.Graph.Nodes.FirstOrDefault((NodeInstance n) => n.Id == node);
		}
		if (nodeInstance != null)
		{
			object part = InputValue(node, "part");
			if (part != null)
			{
				string text = nodeInstance.Texts?.GetValueOrDefault("conditions") ?? "[]";
				Solid solid = (Cfd.IsCfd(nodeInstance.Texts?.GetValueOrDefault("type") ?? "") ? (InputValue(node, "solid") as Solid) : null);
				object key = ((solid == null) ? part : ((object)(part, solid)));
				return await Task.Run(() =>
				{
					TriSurface surf;
					lock (_surfaces)
					{
						if (!_surfaces.TryGetValue(key, out surf))
						{
							if (_surfaces.Count > 8)
							{
								_surfaces.Clear();
							}
							_surfaces[key] = (surf = Cfd.PickSurface(part, solid));
						}
					}
					List<StudyCondition> source = StudyText.ParseConditions(text);
					Vector3 min = surf.Min;
					Vector3 max = surf.Max;
					return new
					{
						Size = Vector3.Distance(min, max),
						Center = V((min + max) / 2f),
						Exact = surf.Face.Any((int f) => f >= 0),
						Conditions = ((IEnumerable<StudyCondition>)source).Select((Func<StudyCondition, object>)((StudyCondition c) =>
						{
							if (!c.NeedsFaces)
							{
								return new
								{
									Id = c.Id,
									Name = c.Name,
									Kind = c.Kind,
									Vector = V(c.Vector),
									Value = c.Value,
									Value2 = c.Value2,
									Area = 0.0,
									Tris = Array.Empty<float>()
								};
							}
							bool[] array = StudyText.Select(surf, c);
							(Vector3 normal, Vector3 centroid, double area) tuple = StudyText.Shape(surf, array);
							Vector3 item = tuple.normal;
							Vector3 item2 = tuple.centroid;
							double item3 = tuple.area;
							List<float> list = new List<float>();
							int num = array.Count((bool x) => x);
							int num2 = Math.Max(1, num / 30000);
							int num3 = 0;
							for (int num4 = 0; num4 < array.Length; num4++)
							{
								if (array[num4] && num3++ % num2 == 0)
								{
									Vector3[] array2 = new Vector3[3]
									{
										surf.A[num4],
										surf.B[num4],
										surf.C[num4]
									};
									for (int num5 = 0; num5 < array2.Length; num5++)
									{
										Vector3 vector = array2[num5];
										list.Add(vector.X);
										list.Add(vector.Y);
										list.Add(vector.Z);
									}
								}
							}
							Vector3 v = StudyText.Force(c, surf, array);
							return new
							{
								Id = c.Id,
								Name = c.Name,
								Kind = c.Kind,
								Vector = V(v),
								Value = c.Value,
								Value2 = c.Value2,
								Dir = c.Dir,
								Area = Math.Round(item3, 2),
								Normal = V(item),
								Centroid = V(item2),
								Tris = list.ToArray()
							};
						})).ToList()
					};
				});
			}
		}
		return null;
		static float[] V(Vector3 v)
		{
			return new float[3] { v.X, v.Y, v.Z };
		}
	}

	public async Task<string> StudySolve(string node)
	{
		NodeInstance nodeInstance;
		lock (_gate)
		{
			nodeInstance = Project.Graph.Nodes.FirstOrDefault((NodeInstance n) => n.Id == node);
		}
		if (nodeInstance == null)
		{
			throw new ArgumentException("No existe ese estudio");
		}
		object obj = InputValue(node, "part");
		if (obj == null)
		{
			throw new ArgumentException("El estudio no tiene pieza: conecta su entrada «Pieza»");
		}
		if (!(Registry.Get(nodeInstance.Type) is StudyNode studyNode))
		{
			throw new ArgumentException("Ese nodo no es un estudio");
		}
		object obj2 = InputValue(node, "solid");
		if (obj2 != null)
		{
			Func<object, string, EvalContext, object> converter = Registry.Converter;
			if (converter != null)
			{
				obj2 = converter(obj2, "solid", new EvalContext(Project.Graph.Settings, _kernel));
			}
		}
		string sig = studyNode.SignatureOf(nodeInstance, obj, obj2 as Solid);
		await Task.CompletedTask;
		Apply(Lista.De<GraphOp>(new SetParamsOp(node, new Dictionary<string, JsonElement> { ["solved"] = JsonSerializer.SerializeToElement(sig) })), "usuario");
		return sig;
	}

	public SimField? ExtraField(string key)
	{
		lock (_extraFields)
		{
			return _extraFields.GetValueOrDefault(key);
		}
	}

	public async Task<JsonElement> StudyMesh(string node)
	{
		NodeInstance nodeInstance;
		lock (_gate)
		{
			nodeInstance = Project.Graph.Nodes.FirstOrDefault((NodeInstance n) => n.Id == node);
		}
		if (nodeInstance != null)
		{
			object part = InputValue(node, "part");
			if (part != null)
			{
				double h = nodeInstance.Params.GetValueOrDefault("h");
				return await Task.Run(() =>
				{
					using (Trace.Begin(node, "malla de cálculo (vista previa)"))
					{
						Dictionary<string, object> value = StudyMeshSpec(new EvalContext(Project.Graph.Settings, _kernel), part, h);
						string text = _kernel.NewWorkFile("resultados", ".evf");
						JsonElement result = Engine.Shared.Call("study.mesh", new Dictionary<string, object>
						{
							["mesh"] = value,
							["field"] = text
						});
						lock (_extraFields)
						{
							_extraFields[node + ":malla"] = new SimField(text);
						}
						return result;
					}
				});
			}
		}
		throw new ArgumentException("El estudio no tiene pieza todavía");
	}

	private static Dictionary<string, object> StudyMeshSpec(EvalContext ctx, object part, double h)
	{
		return StudyNode.MeshFor(ctx, part, h);
	}

	public async Task<SimField?> StudySection(string node, string name, float[] point, float[] normal)
	{
		SimField simField = Field(node);
		if (simField != null)
		{
			string vtu = simField.VtuPath;
			if (vtu != null)
			{
				return await Task.Run(() =>
				{
					string text = _kernel.NewWorkFile("resultados", ".evf");
					Engine.Shared.Call("study.section", new Dictionary<string, object>
					{
						["vtu"] = vtu,
						["name"] = name,
						["point"] = point,
						["normal"] = normal,
						["field"] = text
					});
					return new SimField(text);
				});
			}
		}
		return null;
	}

	public string? StudyReportJson(string node)
	{
		NodeResult nodeResult = Report?.For(node);
		bool flag;
		if ((object)nodeResult != null)
		{
			NodeStatus status = nodeResult.Status;
			if ((uint)status <= 1u)
			{
				flag = true;
				goto IL_002c;
			}
		}
		flag = false;
		goto IL_002c;
		IL_002c:
		string text = (flag ? nodeResult.Key : null);
		if (text == null || !Outputs(text, out NodeOutputs o) || !(o.Values.GetValueOrDefault("report") is StudyReport studyReport))
		{
			return null;
		}
		return studyReport.Json;
	}

	private bool Outputs(string key, out NodeOutputs o)
	{
		if (!_evaluator.TryGetOutputs(key, out o))
		{
			return _preview.TryGetOutputs(key, out o);
		}
		return true;
	}

	private bool PreviewWanted(DesignGraph g)
	{
		if (PreviewEnabled && g.Settings.GetValueOrDefault("preview") != "0")
		{
			return _lastCost > 2500.0;
		}
		return false;
	}

	private static string PreviewVoxel(string voxel)
	{
		return Math.Max(double.Parse(voxel, CultureInfo.InvariantCulture) * 2.0, 0.3).ToString("R", CultureInfo.InvariantCulture);
	}


    /// <summary>The node that feeds input "in" of an analysis node (what it analyses).</summary>
    public string? Upstream(string node)
    {
        lock (_gate) return Project.Graph.Links.FirstOrDefault(l => l.ToNode == node && l.ToPort == "in")?.FromNode;
    }

	public async Task<(byte[] bytes, int triangles, int shown)?> ViewerMesh(string node, string? port, bool full)
	{
		NodeResult nodeResult = Report?.For(node);
		bool flag;
		if ((object)nodeResult != null)
		{
			NodeStatus status = nodeResult.Status;
			if ((uint)status <= 1u)
			{
				flag = true;
				goto IL_00a0;
			}
		}
		flag = false;
		goto IL_00a0;
		IL_00a0:
		string key = (flag ? nodeResult.Key : null);
		if (key == null)
		{
			return null;
		}
		string vkey = $"{key}:{port}:{full}";
		lock (_views)
		{
			if (_views.TryGetValue(vkey, out (byte[], int, int) value))
			{
				return value;
			}
		}
		byte[] plain = await Mesh(node, port);
		if (plain == null)
		{
			return null;
		}
		(byte[], int, int) value2 = await Task.Run(() =>
		{
			using (Trace.Begin(node, full ? "malla completa para el visor" : "malla para el visor"))
			{
				bool flag2 = ((port == null || port == "out") ? true : false);
				float[] cornerNormals = ((flag2 && Outputs(key, out NodeOutputs o) && o.Values.GetValueOrDefault("out") is BrepShape brepShape) ? brepShape.Surface.CornerNormals : null);
				int triangles;
				int shownTriangles;
				return (b: ViewMesh.ForViewer(plain, full, out triangles, out shownTriangles, cornerNormals), t: triangles, s: shownTriangles);
			}
		});
		lock (_views)
		{
			if (_views.Count > 24)
			{
				_views.Clear();
			}
			_views[vkey] = value2;
		}
		return value2;
	}

	public async Task<byte[]?> Mesh(string node, string? port = null)
	{
		NodeResult nodeResult = Report?.For(node);
		bool flag;
		if ((object)nodeResult != null)
		{
			NodeStatus status = nodeResult.Status;
			if ((uint)status <= 1u)
			{
				flag = true;
				goto IL_0072;
			}
		}
		flag = false;
		goto IL_0072;
		IL_0072:
		string key = (flag ? nodeResult.Key : null);
		if (key == null)
		{
			return null;
		}
		string mkey = key + ":" + port;
		lock (_meshes)
		{
			if (_meshes.TryGetValue(mkey, out byte[] value))
			{
				return value;
			}
		}
		byte[] array = await Task.Run(() =>
		{
			if (!Outputs(key, out NodeOutputs o))
			{
				return (byte[])null;
			}
			using (Trace.Begin(node, "malla para el visor"))
			{
				object obj = ((port != null) ? o.Values.GetValueOrDefault(port) : (o.Values.GetValueOrDefault("out") ?? o.Values.GetValueOrDefault("view") ?? o.Values.GetValueOrDefault("surf") ?? o.Values.GetValueOrDefault("build") ?? o.Values.GetValueOrDefault("layers")));
				if (obj is BuildPlate b)
				{
					return MeshExport.ToBinary(b);
				}
				if (obj is LayerStack layerStack)
				{
					return MeshExport.ToBinary(layerStack.Build);
				}
				if (obj is Solid solid)
				{
					TriSurface source = solid.Source;
					if (source != null)
					{
						return MeshExport.ToBinary(source, all: true, faces: true);
					}
					return MeshExport.ToBinary(solid);
				}
				if (obj is TriSurface s)
				{
					return MeshExport.ToBinary(s);
				}
				if (obj is BrepShape brepShape)
				{
					return MeshExport.ToBinary(brepShape.Surface, all: true, faces: true);
				}
				return (byte[])null;
			}
		});
		if (array == null)
		{
			return null;
		}
		lock (_meshes)
		{
			if (_meshes.Count > 24)
			{
				_meshes.Clear();
			}
			_meshes[mkey] = array;
		}
		return array;
	}


    public Task<string?> ExportStl(string node) => Export(node, "stl");


    /// <summary>Stores an uploaded file in the project's "importados" folder and returns its full path.</summary>
    public async Task<string> SaveUpload(string fileName, Stream content)
    {
        var name = Path.GetFileName(fileName);
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (!(ext is ".stl" or ".3mf" or ".stp" or ".step" or ".vtu" or ".vtk" or ".inp" or ".bdf" or ".nas" or ".msh"))
            throw new ArgumentException("Se pueden subir STL, 3MF, STEP o resultados (VTU, VTK, INP, BDF, MSH)");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.StartsWith('.')) throw new ArgumentException("Nombre de fichero no válido");
        var dir = Path.Combine(Project.Folder, "importados");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        await using (var f = File.Create(path)) await content.CopyToAsync(f);
        return path;
    }


    /// <summary>Writes the node's result to the project's exportaciones folder as STL or 3MF.</summary>
    /// <summary>Formats a node's result can be written to: exact bodies to STEP, voxel bodies to STL/3MF/CLI, results to VTU.</summary>
    public static string[] FormatsFor(object? value) => value switch
    {
        BrepShape => ["step", "stl"],
        Solid => ["stl", "3mf", "cli"],
        SimField => ["vtu"],
        BuildPlate => ["stl", "3mf"],
        LayerStack => ["cli"],
        _ => [],
    };

	public async Task<string?> Export(string node, string format, string port = "out", double layerMm = 0.04)
	{
		NodeResult nodeResult = Report?.For(node);
		bool flag;
		if ((object)nodeResult != null)
		{
			NodeStatus status = nodeResult.Status;
			if ((uint)status <= 1u)
			{
				flag = true;
				goto IL_008a;
			}
		}
		flag = false;
		goto IL_008a;
		IL_008a:
		string key = (flag ? nodeResult.Key : null);
		if (key == null)
		{
			return null;
		}
		string text = Path.Combine(Project.Folder, "exportaciones");
		Directory.CreateDirectory(text);
		string path = text;
		DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(2, 4);
		defaultInterpolatedStringHandler.AppendFormatted(node);
		string text2 = port;
		flag = ((text2 == "out" || text2 == "field") ? true : false);
		defaultInterpolatedStringHandler.AppendFormatted(flag ? "" : ("-" + port));
		defaultInterpolatedStringHandler.AppendLiteral("-");
		defaultInterpolatedStringHandler.AppendFormatted(key.Substring(0, 8));
		defaultInterpolatedStringHandler.AppendLiteral(".");
		defaultInterpolatedStringHandler.AppendFormatted(format);
		string path2 = Path.Combine(path, defaultInterpolatedStringHandler.ToStringAndClear());
		string material = Materials.For(Project.Graph).Name;
		return await Task.Run(() =>
		{
			if (!Outputs(key, out NodeOutputs o))
			{
				return (string)null;
			}
			using (Trace.Begin(node, "exportar " + format.ToUpperInvariant()))
			{
				object obj = Main(o, port);
				if (!FormatsFor(obj).Contains(format))
				{
					throw new ArgumentException("Este resultado se exporta como " + string.Join(", ", from f in FormatsFor(obj)
						select f.ToUpperInvariant()));
				}
				object obj2 = obj;
				if (!(obj2 is BrepShape brepShape))
				{
					if (!(obj2 is SimField { VtuPath: var vtuPath }))
					{
						if (!(obj2 is LayerStack layerStack))
						{
							if (!(obj2 is BuildPlate b))
							{
								if (obj2 is Solid solid)
								{
									if (format == "3mf")
									{
										MeshExport.Save3mf(solid, path2, node, material);
									}
									else
									{
										Solid solid2 = solid;
										if (format == "cli")
										{
											solid2.Voxels.SaveToCliFile(path2, (float)layerMm, CliIo.EFormat.FirstLayerWithContent, bUseAbsXYOrigin: true);
										}
										else
										{
											MeshExport.SaveStl(solid, path2);
										}
									}
								}
							}
							else
							{
								MeshExport.SaveBuild(b, path2, format, material);
							}
						}
						else
						{
							File.Copy(layerStack.CliPath, path2, overwrite: true);
						}
					}
					else
					{
						if (vtuPath == null)
						{
							throw new InvalidOperationException("Sin fichero VTU");
						}
						File.Copy(vtuPath, path2, overwrite: true);
					}
				}
				else if (format == "step")
				{
					Engine.Shared.Call("brep.export_step", new Dictionary<string, object>
					{
						["shape"] = brepShape.Path,
						["path"] = path2
					});
				}
				else
				{
					MeshExport.SaveStl(brepShape.Surface, path2);
				}
				return path2;
			}
		});
	}

	public SimField? Field(string node)
	{
		NodeResult nodeResult = Report?.For(node);
		bool flag;
		if ((object)nodeResult != null)
		{
			NodeStatus status = nodeResult.Status;
			if ((uint)status <= 1u)
			{
				flag = true;
				goto IL_002a;
			}
		}
		flag = false;
		goto IL_002a;
		IL_002a:
		string text = (flag ? nodeResult.Key : null);
		if (text == null)
		{
			return null;
		}
		if (!Outputs(text, out NodeOutputs o))
		{
			return null;
		}
		return o.Values.GetValueOrDefault("field") as SimField;
	}

	public string[] Formats(string node)
	{
		NodeResult nodeResult = Report?.For(node);
		bool flag;
		if ((object)nodeResult != null)
		{
			NodeStatus status = nodeResult.Status;
			if ((uint)status <= 1u)
			{
				flag = true;
				goto IL_002a;
			}
		}
		flag = false;
		goto IL_002a;
		IL_002a:
		string text = (flag ? nodeResult.Key : null);
		if (text == null || !Outputs(text, out NodeOutputs o))
		{
			return Array.Empty<string>();
		}
		return FormatsFor(Main(o, "out"));
	}


    /// <summary>The value a node is exported and shown by: the requested port, else its main result.</summary>
    static object? Main(NodeOutputs o, string port) =>
        o.Values.GetValueOrDefault(port) ?? o.Values.GetValueOrDefault("out") ?? o.Values.GetValueOrDefault("layers")
        ?? o.Values.GetValueOrDefault("build") ?? o.Values.GetValueOrDefault("field");

	private NodeOutputs? Outputs(string node)
	{
		NodeResult nodeResult = Report?.For(node);
		bool flag;
		if ((object)nodeResult != null)
		{
			NodeStatus status = nodeResult.Status;
			if ((uint)status <= 1u)
			{
				flag = true;
				goto IL_002a;
			}
		}
		flag = false;
		goto IL_002a;
		IL_002a:
		string text = (flag ? nodeResult.Key : null);
		if (text == null || !Outputs(text, out NodeOutputs o))
		{
			return null;
		}
		return o;
	}

	public object? BuildInfo(string node)
	{
		NodeOutputs nodeOutputs = Outputs(node);
		if (nodeOutputs == null)
		{
			return null;
		}
		LayerStack layerStack = nodeOutputs.Values.GetValueOrDefault("layers") as LayerStack;
		BuildPlate buildPlate = layerStack?.Build ?? (nodeOutputs.Values.GetValueOrDefault("build") as BuildPlate);
		MachineProfile machineProfile = buildPlate?.Machine ?? (nodeOutputs.Values.GetValueOrDefault("machine") as MachineProfile);
		if ((object)machineProfile == null)
		{
			return null;
		}
		return new
		{
			Machine = new
			{
				Name = machineProfile.Name,
				X = machineProfile.SizeX,
				Y = machineProfile.SizeY,
				Z = machineProfile.SizeZ,
				Material = machineProfile.Material.Name
			},
			Supports = (buildPlate?.Supports != null),
			Regions = (buildPlate?.Supports?.Regions.Where((SupportRegion r) => r.Cells > 0).Select((SupportRegion r) => new
			{
				Id = r.Id,
				Kind = r.Kind,
				Type = r.Type,
				Area = Math.Round(r.ProjArea, 2),
				Z = Math.Round(r.Low.Z, 2)
			}).ToArray() ?? []),
			Layers = (layerStack?.Layers.Length ?? 0),
			LayerMm = (layerStack?.LayerMm ?? 0.0)
		};
	}

	public object? Layer(string node, int index)
	{
		if (!(Outputs(node)?.Values.GetValueOrDefault("layers") is LayerStack layerStack) || layerStack.Layers.Length == 0)
		{
			return null;
		}
		Layer layer = layerStack.Layers[Math.Clamp(index, 0, layerStack.Layers.Length - 1)];
		return new
		{
			Index = Math.Clamp(index, 0, layerStack.Layers.Length - 1),
			Count = layerStack.Layers.Length,
			Z = layer.Z,
			Contours = layer.PartContours.Select(R),
			Hatch = R(layer.PartHatch),
			UpHatch = R(layer.UpHatch),
			DownHatch = R(layer.DownHatch),
			SupportContours = layer.SupportContours.Select(R),
			SupportHatch = R(layer.SupportHatch)
		};
		static double[] R(float[] a)
		{
			return a.Select((float v) => Math.Round(v, 3)).ToArray();
		}
	}


    public object EngineStatus() => new { Engine.Shared.State, Motor = Engine.MotorDir(), Engine.Shared.LastError };


    public void Dispose() { _queue.Writer.TryComplete(); _geo.Dispose(); Engine.Shared.Dispose(); }
}


public sealed record EvalProgress(long Revision, int Index, int Total, string Node, DateTime StartedUtc)
{

    public double ElapsedMs => (DateTime.UtcNow - StartedUtc).TotalMilliseconds;

	public bool Preview { get; init; }

	public IReadOnlyList<object> Running => ((IEnumerable<NodeProgress>)NodeProgress.All).Select((Func<NodeProgress, object>)((NodeProgress p) => new
	{
		Node = p.Node,
		Text = p.Text,
		Fraction = p.Fraction,
		Live = (p.Live != null),
		Version = p.Version
	})).ToList();
}

