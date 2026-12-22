using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Everest.Core;
using Everest.Geometry;

namespace Everest.Api;

public sealed class Explorer(EverestService svc)
{
	public sealed record Sweep(string Node, string Param, double[] Values);

	public sealed record Row(int Index, Dictionary<string, double> Values, Dictionary<string, Dictionary<string, double>> Metrics, string Status, string? Error, double Seconds);

	private readonly object _gate = new object();

	private List<Row> _rows = new List<Row>();

	private List<Sweep> _sweeps = new List<Sweep>();

	private string? _show;

	private int _total;

	private bool _running;

	private CancellationTokenSource? _cancel;

	private Evaluator? _ev;

	private readonly Dictionary<int, Dictionary<string, string>> _keys = new Dictionary<int, Dictionary<string, string>>();

	public object State()
	{
		lock (_gate)
		{
			return new
			{
				Running = _running,
				Total = _total,
				Done = _rows.Count,
				Sweeps = _sweeps,
				Show = _show,
				Rows = _rows.ToList()
			};
		}
	}

	public object Start(List<Sweep> sweeps, string? show)
	{
		int count = sweeps.Count;
		if ((count < 1 || count > 2) ? true : false)
		{
			throw new ArgumentException("Elige uno o dos parámetros para barrer");
		}
		foreach (Sweep sweep in sweeps)
		{
			count = sweep.Values.Length;
			if ((count < 1 || count > 40) ? true : false)
			{
				throw new ArgumentException("Entre 1 y 40 valores por parámetro");
			}
		}
		List<double[]> combos = ((sweeps.Count == 1) ? sweeps[0].Values.Select((double v) => new double[1] { v }).ToList() : sweeps[0].Values.SelectMany((double a) => sweeps[1].Values.Select((double b) => new double[2] { a, b })).ToList());
		if (combos.Count > 100)
		{
			throw new ArgumentException("Como mucho 100 variantes de una vez");
		}
		DesignGraph baseGraph;
		lock (svc.Gate)
		{
			baseGraph = svc.Project.Graph.Clone();
		}
		foreach (Sweep sweep2 in sweeps)
		{
			if (baseGraph.Find(sweep2.Node) == null)
			{
				throw new ArgumentException("No existe el nodo «" + sweep2.Node + "»");
			}
		}
		lock (_gate)
		{
			_cancel?.Cancel();
			_cancel = new CancellationTokenSource();
			_rows = new List<Row>();
			_sweeps = sweeps;
			_total = combos.Count;
			_running = true;
			_show = show ?? baseGraph.Display;
			_keys.Clear();
			_ev?.Dispose();
			_ev = new Evaluator(svc.Registry);
		}
		CancellationToken token = _cancel.Token;
		Evaluator ev = _ev;
		Task.Run(() =>
		{
			using (Trace.Begin(null, "explorador de variantes"))
			{
				for (int i = 0; i < combos.Count; i++)
				{
					if (token.IsCancellationRequested)
					{
						break;
					}
					DesignGraph designGraph = baseGraph.Clone();
					Dictionary<string, double> dictionary = new Dictionary<string, double>();
					for (int j = 0; j < sweeps.Count; j++)
					{
						new SetParamsOp(sweeps[j].Node, new Dictionary<string, JsonElement> { [sweeps[j].Param] = JsonSerializer.SerializeToElement(combos[i][j]) }).Apply(designGraph, svc.Registry);
						dictionary[sweeps[j].Node + "." + sweeps[j].Param] = combos[i][j];
					}
					DateTime utcNow = DateTime.UtcNow;
					Row item;
					try
					{
						EvalReport evalReport = ev.Evaluate(designGraph, new EvalContext(designGraph.Settings, svc.Kernel), 1L, null, token);
						Dictionary<string, Dictionary<string, double>> metrics = evalReport.Nodes.Where((NodeResult n) => n.Metrics.Count > 0).ToDictionary((NodeResult n) => n.Node, (NodeResult n) => new Dictionary<string, double>(n.Metrics));
						NodeResult nodeResult = evalReport.Nodes.FirstOrDefault((NodeResult n) => n.Status == NodeStatus.Error);
						item = new Row(i, dictionary, metrics, ((object)nodeResult == null) ? "ok" : "error", ((object)nodeResult == null) ? null : (nodeResult.Node + ": " + nodeResult.Error), (DateTime.UtcNow - utcNow).TotalSeconds);
						lock (_gate)
						{
							_keys[i] = evalReport.Nodes.Where((NodeResult n) =>
							{
								NodeStatus status = n.Status;
								return (uint)status <= 1u;
							}).ToDictionary((NodeResult n) => n.Node, (NodeResult n) => n.Key);
						}
					}
					catch (OperationCanceledException)
					{
						break;
					}
					catch (Exception ex2)
					{
						item = new Row(i, dictionary, new Dictionary<string, Dictionary<string, double>>(), "error", ex2.Message, (DateTime.UtcNow - utcNow).TotalSeconds);
					}
					lock (_gate)
					{
						_rows.Add(item);
					}
				}
				lock (_gate)
				{
					_running = false;
				}
			}
		});
		return State();
	}

	public void Stop()
	{
		lock (_gate)
		{
			_cancel?.Cancel();
		}
	}

	public byte[]? Mesh(int index, string node)
	{
		Evaluator ev;
		string text;
		lock (_gate)
		{
			ev = _ev;
			text = ((_keys.TryGetValue(index, out Dictionary<string, string> value) && value.TryGetValue(node, out var value2)) ? value2 : null);
		}
		if (ev == null || text == null || !ev.TryGetOutputs(text, out NodeOutputs outputs))
		{
			return null;
		}
		object obj = outputs.Values.GetValueOrDefault("out") ?? outputs.Values.GetValueOrDefault("view") ?? outputs.Values.GetValueOrDefault("build");
		byte[] array;
		if (!(obj is BuildPlate b))
		{
			if (obj is Solid solid)
			{
				TriSurface source = solid.Source;
				array = ((source == null) ? MeshExport.ToBinary(solid) : MeshExport.ToBinary(source, all: true));
			}
			else
			{
				array = ((!(obj is BrepShape brepShape)) ? null : MeshExport.ToBinary(brepShape.Surface, all: true));
			}
		}
		else
		{
			array = MeshExport.ToBinary(b);
		}
		byte[] array2 = array;
		int triangles;
		int shownTriangles;
		if (array2 != null)
		{
			return ViewMesh.ForViewer(array2, full: false, out triangles, out shownTriangles);
		}
		return null;
	}

	public List<GraphOp> Apply(int index)
	{
		Row row;
		List<Sweep> sweeps;
		lock (_gate)
		{
			row = _rows.FirstOrDefault((Row r) => r.Index == index);
			sweeps = _sweeps;
		}
		if ((object)row == null)
		{
			throw new ArgumentException("No existe esa variante");
		}
		return ((IEnumerable<Sweep>)sweeps).Select((Func<Sweep, GraphOp>)((Sweep s) => new SetParamsOp(s.Node, new Dictionary<string, JsonElement> { [s.Param] = JsonSerializer.SerializeToElement(row.Values[s.Node + "." + s.Param]) }))).ToList();
	}
}
