using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Everest.Core;

public enum NodeStatus { Computed, Cached, Incomplete, Error }

public sealed record NodeResult(string Node, string Key, NodeStatus Status, double Ms, IReadOnlyDictionary<string, double> Metrics, string? Error, IReadOnlyList<TraceItem>? Trace = null);


public sealed record EvalReport(long Revision, IReadOnlyList<NodeResult> Nodes, double TotalMs)
{
	public bool Preview { get; init; }

    public int Computed => Nodes.Count(n => n.Status == NodeStatus.Computed);

    public int Cached => Nodes.Count(n => n.Status == NodeStatus.Cached);

    public NodeResult? For(string node) => Nodes.FirstOrDefault(n => n.Node == node);
}


/// <summary>
/// Evaluates a design graph incrementally. Every node result is keyed by a hash of its type, version,
/// parameters, global settings and the keys of its inputs. A change only recomputes the nodes whose key changed;
/// everything else comes from the cache.
/// </summary>
public sealed class Evaluator(NodeRegistry registry, int keepExtra = 48) : IDisposable
{
	private sealed class Entry(NodeOutputs outputs)
	{
		public NodeOutputs Outputs = outputs;

		public long LastUse;

		public IReadOnlyList<TraceItem>? Trace;

		public double Ms;
	}

	private sealed class Flight
	{
		public required Task<NodeResult> Task;

		public required CancellationTokenSource Cts;

		public required HashSet<string> Inputs;
	}

	private sealed record Plan(NodeInstance Node, NodeType Type, string Key, Dictionary<string, string> Texts, List<(PortDef input, Link link)> Links, string? Missing);

	private readonly Dictionary<string, Entry> _cache = new Dictionary<string, Entry>();

	private long _tick;

	private readonly Dictionary<string, Flight> _flights = new Dictionary<string, Flight>();

	public static readonly HashSet<string> NonGeometricSettings = new HashSet<string> { "material" };

	private readonly Dictionary<CancellationTokenSource, Flight> _leaving = new Dictionary<CancellationTokenSource, Flight>();

	public IResultStore? Store { get; set; }

	public static int MaxParallel { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

	private void CancelFlights(HashSet<string>? keep = null)
	{
		List<Flight> list;
		lock (_flights)
		{
			list = (from kv in _flights
				where keep == null || !keep.Contains(kv.Key)
				select kv.Value).ToList();
		}
		foreach (Flight item in list)
		{
			item.Cts.Cancel();
		}
	}

	public void CancelAll()
	{
		CancelFlights();
	}

	public bool TryGetOutputs(string key, out NodeOutputs outputs)
	{
		Entry valueOrDefault;
		lock (_cache)
		{
			valueOrDefault = _cache.GetValueOrDefault(key);
		}
		if (valueOrDefault != null)
		{
			outputs = valueOrDefault.Outputs;
			return true;
		}
		outputs = null;
		return false;
	}

	public EvalReport Evaluate(DesignGraph g, EvalContext ctx, long revision, Action<int, int, string>? progress = null, CancellationToken cancel = default(CancellationToken), bool preview = false, CancellationToken supersede = default(CancellationToken), Action<EvalReport>? partial = null)
	{
		Stopwatch total = Stopwatch.StartNew();
		EvalCancel.Current = cancel;
		string value = string.Join(";", from k in g.Settings.Where((KeyValuePair<string, string> k) => !NonGeometricSettings.Contains(k.Key)).OrderBy((KeyValuePair<string, string> k) => k.Key, StringComparer.Ordinal)
			select k.Key + "=" + k.Value);
		List<NodeInstance> order = g.TopologicalOrder();
		Dictionary<string, Plan> plan = new Dictionary<string, Plan>();
		foreach (NodeInstance n in order)
		{
			NodeType nodeType = registry.Get(n.Type);
			StringBuilder stringBuilder = new StringBuilder();
			stringBuilder.Append(nodeType.Id).Append('@').Append(nodeType.Version)
				.Append('|')
				.Append(value)
				.Append('|');
			Dictionary<string, string> dictionary = nodeType.Params.Where((ParamDef p) => p.Kind == ParamKind.Text).ToDictionary((ParamDef p) => p.Name, (ParamDef p) => n.Texts?.GetValueOrDefault(p.Name) ?? p.DefaultText ?? "");
			foreach (KeyValuePair<string, string> item in dictionary)
			{
				stringBuilder.Append(item.Key).Append("=\"").Append(item.Value)
					.Append("\";");
			}
			foreach (ParamDef item2 in nodeType.Params.Where((ParamDef p) => p.Kind != ParamKind.Text))
			{
				stringBuilder.Append(item2.Name).Append('=').Append((n.Params.TryGetValue(item2.Name, out var value2) ? value2 : item2.Default).ToString("R", CultureInfo.InvariantCulture))
					.Append(';');
			}
			foreach (string usesSetting in nodeType.UsesSettings)
			{
				stringBuilder.Append('$').Append(usesSetting).Append('=')
					.Append(g.Settings.GetValueOrDefault(usesSetting))
					.Append(';');
			}
			List<(PortDef, Link)> list = new List<(PortDef, Link)>();
			List<string> list2 = new List<string>();
			foreach (PortDef input in nodeType.Inputs)
			{
				Link link = g.Links.FirstOrDefault((Link l) => l.ToNode == n.Id && l.ToPort == input.Name);
				if ((object)link == null && input.Optional)
				{
					stringBuilder.Append('|').Append(input.Name).Append("<none");
					continue;
				}
				if ((object)link == null)
				{
					list2.Add(input.Label);
					continue;
				}
				string value3 = (plan.TryGetValue(link.FromNode, out Plan value4) ? value4.Key : "?");
				stringBuilder.Append('|').Append(input.Name).Append('<')
					.Append(value3)
					.Append(':')
					.Append(link.FromPort);
				list.Add((input, link));
			}
			string value5;
			try
			{
				value5 = nodeType.ExtraKey(new NodeInputs(new Dictionary<string, double>(), new Dictionary<string, object>(), dictionary));
			}
			catch (Exception ex)
			{
				value5 = "!" + ex.Message;
			}
			stringBuilder.Append("|extra=").Append(value5);
			string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stringBuilder.ToString()))).Substring(0, 16);
			plan[n.Id] = new Plan(n, nodeType, key, dictionary, list, (list2.Count == 0) ? null : ("Falta conectar: " + string.Join(", ", list2)));
		}
		CancelFlights(plan.Values.Select((Plan p) => p.Key).ToHashSet());
		Dictionary<string, NodeResult> results = new Dictionary<string, NodeResult>();
		HashSet<string> ok = new HashSet<string>();
		HashSet<string> hashSet = new HashSet<string>();
		HashSet<string> pending = new HashSet<string>(order.Select((NodeInstance nodeInstance) => nodeInstance.Id));
		Dictionary<string, Flight> running = new Dictionary<string, Flight>();
		bool flag = false;
		int num = 0;
		Exception ex2 = null;
		while (pending.Count > 0 || running.Count > 0)
		{
			if (ex2 == null && cancel.IsCancellationRequested)
			{
				ex2 = new OperationCanceledException(cancel);
				foreach (Flight value7 in running.Values)
				{
					value7.Cts.Cancel();
				}
			}
			if (ex2 == null && supersede.IsCancellationRequested)
			{
				throw new OperationCanceledException(supersede);
			}
			if (ex2 == null)
			{
				foreach (string item3 in order.Select((NodeInstance nodeInstance) => nodeInstance.Id).Where(pending.Contains).ToList())
				{
					if (running.Count >= MaxParallel)
					{
						break;
					}
					Plan plan2 = plan[item3];
					if (!Ready(plan2))
					{
						continue;
					}
					pending.Remove(item3);
					if (plan2.Missing != null)
					{
						results[item3] = new NodeResult(item3, plan2.Key, NodeStatus.Incomplete, 0.0, new Dictionary<string, double>(), plan2.Missing);
						continue;
					}
					(PortDef, Link) tuple = plan2.Links.FirstOrDefault(((PortDef input, Link link) l) => !ok.Contains(l.link.FromNode));
					if ((object)tuple.Item2 != null)
					{
						results[item3] = new NodeResult(item3, plan2.Key, NodeStatus.Incomplete, 0.0, new Dictionary<string, double>(), "Esperando a «" + NameOf(tuple.Item2.FromNode) + "»");
						continue;
					}
					Flight valueOrDefault;
					lock (_flights)
					{
						valueOrDefault = _flights.GetValueOrDefault(plan2.Key);
					}
					if (valueOrDefault != null)
					{
						CancellationTokenSource cts = valueOrDefault.Cts;
						if (cts != null && !cts.IsCancellationRequested)
						{
							progress?.Invoke(++num, order.Count, item3);
							running[item3] = valueOrDefault;
							continue;
						}
					}
					Entry valueOrDefault2;
					lock (_cache)
					{
						valueOrDefault2 = _cache.GetValueOrDefault(plan2.Key);
					}
					if (valueOrDefault2 != null)
					{
						valueOrDefault2.LastUse = Interlocked.Increment(ref _tick);
						hashSet.Add(plan2.Key);
						ok.Add(item3);
						flag = true;
						results[item3] = new NodeResult(item3, plan2.Key, NodeStatus.Cached, valueOrDefault2.Ms, valueOrDefault2.Outputs.Metrics, null, valueOrDefault2.Trace);
						continue;
					}
					if (preview && plan2.Type.Heavy)
					{
						IResultStore? store = Store;
						if (store == null || !store.Has(plan2.Key))
						{
							results[item3] = new NodeResult(item3, plan2.Key, NodeStatus.Incomplete, 0.0, new Dictionary<string, double>(), "Vista previa: este cálculo se hace en la pasada final");
							continue;
						}
					}
					progress?.Invoke(++num, order.Count, item3);
					Dictionary<string, object> dictionary2 = new Dictionary<string, object>();
					foreach (var (portDef, link2) in plan2.Links)
					{
						lock (_cache)
						{
							dictionary2[portDef.Name] = _cache[plan[link2.FromNode].Key].Outputs.Values[link2.FromPort];
						}
					}
					running[item3] = Start(plan2, dictionary2, ctx, plan2.Links.Select(((PortDef input, Link link) l) => plan[l.link.FromNode].Key).ToHashSet());
				}
			}
			if (running.Count == 0)
			{
				if (ex2 != null || pending.Count == 0)
				{
					break;
				}
				foreach (string item4 in pending)
				{
					results[item4] = new NodeResult(item4, plan[item4].Key, NodeStatus.Incomplete, 0.0, new Dictionary<string, double>(), "No se pudo ordenar el grafo");
				}
				break;
			}
			using (CancellationTokenSource cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancel, supersede))
			{
				Task[] tasks = ((IEnumerable<Task>)running.Values.Select((Flight f) => f.Task)).ToArray();
				try
				{
					if (((ex2 == null) ? Task.WaitAny(tasks, 400, cancellationTokenSource.Token) : Task.WaitAny(tasks)) < 0)
					{
						if (flag && partial != null)
						{
							flag = false;
							partial(Report());
						}
						Task.WaitAny(tasks, cancellationTokenSource.Token);
					}
				}
				catch (OperationCanceledException)
				{
					continue;
				}
			}
			foreach (var (text2, flight2) in running.Where((KeyValuePair<string, Flight> kv) => kv.Value.Task.IsCompleted).ToList())
			{
				running.Remove(text2);
				if (flight2.Task.IsCompletedSuccessfully)
				{
					NodeResult nodeResult = flight2.Task.Result with
					{
						Node = text2
					};
					results[text2] = nodeResult;
					flag = true;
					NodeStatus status = nodeResult.Status;
					if ((uint)status <= 1u)
					{
						hashSet.Add(nodeResult.Key);
						ok.Add(text2);
					}
				}
				else if (ex2 == null)
				{
					ex2 = new OperationCanceledException(cancel);
				}
			}
		}
		if (ex2 != null)
		{
			throw (ex2 as OperationCanceledException) ?? new OperationCanceledException(cancel);
		}
		Evict(hashSet);
		return Report();
		string NameOf(string id)
		{
			NodeInstance nodeInstance = g.Nodes.First((NodeInstance nodeInstance2) => nodeInstance2.Id == id);
			string label = nodeInstance.Label;
			if (label == null || label.Length <= 0)
			{
				return registry.Get(nodeInstance.Type).Label;
			}
			return label;
		}
		bool Ready(Plan p)
		{
			return p.Links.All(((PortDef input, Link link) l) => !pending.Contains(l.link.FromNode) && !running.ContainsKey(l.link.FromNode));
		}
		EvalReport Report()
		{
			return new EvalReport(revision, order.Select((NodeInstance nodeInstance) => (!results.TryGetValue(nodeInstance.Id, out NodeResult value6)) ? new NodeResult(nodeInstance.Id, plan[nodeInstance.Id].Key, NodeStatus.Incomplete, 0.0, new Dictionary<string, double>(), null) : value6).ToList(), total.Elapsed.TotalMilliseconds)
			{
				Preview = preview
			};
		}
	}

	private Flight Start(Plan p, Dictionary<string, object> ports, EvalContext ctx, HashSet<string> inputs)
	{
		CancellationTokenSource cts = new CancellationTokenSource();
		lock (_flights)
		{
			Task<NodeResult> task = new Task<NodeResult>(() =>
			{
				try
				{
					return Run(p, ports, ctx, cts.Token);
				}
				finally
				{
					lock (_flights)
					{
						if (_flights.TryGetValue(p.Key, out Flight value) && value.Cts == cts)
						{
							_flights.Remove(p.Key);
						}
					}
					lock (_leaving)
					{
						_leaving.Remove(cts);
					}
				}
			});
			Flight flight = new Flight
			{
				Task = task,
				Cts = cts,
				Inputs = inputs
			};
			_flights[p.Key] = flight;
			lock (_leaving)
			{
				_leaving[cts] = flight;
			}
			task.Start(TaskScheduler.Default);
			return flight;
		}
	}

	private NodeResult Run(Plan p, Dictionary<string, object> ports, EvalContext ctx, CancellationToken cancel)
	{
		NodeInstance n = p.Node;
		NodeType type = p.Type;
		EvalCancel.Current = cancel;
		Stopwatch stopwatch = Stopwatch.StartNew();
		Trace.Scope scope = Trace.Begin(n.Id, type.Label);
		try
		{
			StoredResult storedResult = Store?.Load(p.Key, ctx);
			if ((object)storedResult != null)
			{
				scope.Dispose();
				lock (_cache)
				{
					_cache[p.Key] = new Entry(storedResult.Outputs)
					{
						LastUse = Interlocked.Increment(ref _tick),
						Trace = storedResult.Trace,
						Ms = storedResult.Ms
					};
				}
				return new NodeResult(n.Id, p.Key, NodeStatus.Cached, storedResult.Ms, storedResult.Outputs.Metrics, null, storedResult.Trace);
			}
			Dictionary<string, double> parameters = type.Params.Where((ParamDef q) => q.Kind != ParamKind.Text).ToDictionary((ParamDef q) => q.Name, (ParamDef q) => (!n.Params.TryGetValue(q.Name, out var value2)) ? q.Default : value2);
			Func<object, string, EvalContext, object> converter = registry.Converter;
			if (converter != null)
			{
				foreach (PortDef input in type.Inputs)
				{
					if (ports.TryGetValue(input.Name, out object value))
					{
						ports[input.Name] = converter(value, input.DataType, ctx);
					}
				}
			}
			NodeProgress.Current = new NodeProgress(n.Id);
			NodeOutputs nodeOutputs = type.Evaluate(ctx, new NodeInputs(parameters, ports, p.Texts));
			scope.Dispose();
			double totalMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
			Store?.Save(p.Key, nodeOutputs, scope.Items, totalMilliseconds);
			lock (_cache)
			{
				_cache[p.Key] = new Entry(nodeOutputs)
				{
					LastUse = Interlocked.Increment(ref _tick),
					Trace = scope.Items,
					Ms = totalMilliseconds
				};
			}
			return new NodeResult(n.Id, p.Key, NodeStatus.Computed, totalMilliseconds, nodeOutputs.Metrics, null, scope.Items);
		}
		catch (Exception) when (cancel.IsCancellationRequested)
		{
			throw new OperationCanceledException(cancel);
		}
		catch (PendingException ex2)
		{
			scope.Dispose();
			return new NodeResult(n.Id, p.Key, NodeStatus.Incomplete, stopwatch.Elapsed.TotalMilliseconds, new Dictionary<string, double>(), ex2.Message, scope.Items);
		}
		catch (Exception ex3)
		{
			scope.Dispose();
			return new NodeResult(n.Id, p.Key, NodeStatus.Error, stopwatch.Elapsed.TotalMilliseconds, new Dictionary<string, double>(), ex3.Message, scope.Items);
		}
		finally
		{
			scope.Dispose();
			NodeProgress.Current = null;
		}
	}

	private void Evict(HashSet<string> used)
	{
		HashSet<string> busy;
		lock (_leaving)
		{
			busy = _leaving.Values.SelectMany((Flight f) => f.Inputs).ToHashSet();
		}
		List<KeyValuePair<string, Entry>> list;
		lock (_cache)
		{
			list = (from kv in _cache
				where !used.Contains(kv.Key) && !busy.Contains(kv.Key)
				orderby kv.Value.LastUse descending
				select kv).Skip(keepExtra).ToList();
		}
		foreach (var (key, entry2) in list)
		{
			lock (_cache)
			{
				_cache.Remove(key);
			}
			foreach (object value in entry2.Outputs.Values.Values)
			{
				(value as IDisposable)?.Dispose();
			}
		}
	}

	public void Clear()
	{
		CancelAll();
		Task[] tasks;
		lock (_leaving)
		{
			tasks = ((IEnumerable<Flight>)_leaving.Values).Select((Func<Flight, Task>)((Flight f) => f.Task)).ToArray();
		}
		try
		{
			Task.WaitAll(tasks);
		}
		catch (AggregateException)
		{
		}
		lock (_cache)
		{
			foreach (Entry value in _cache.Values)
			{
				foreach (object value2 in value.Outputs.Values.Values)
				{
					(value2 as IDisposable)?.Dispose();
				}
			}
		}
		lock (_cache)
		{
			_cache.Clear();
		}
	}


    public void Dispose() => Clear();
}

