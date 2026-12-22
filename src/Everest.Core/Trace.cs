using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Everest.Core;

public static class Trace
{
	private sealed class Frame(string lib, string op)
	{
		public readonly string Lib = lib;

		public readonly string Op = op;

		public readonly long Start = Stopwatch.GetTimestamp();

		public double Child;
	}

	private sealed class Collector(string? node)
	{
		public readonly string? Node = node;

		public readonly int Owner = Environment.CurrentManagedThreadId;

		public readonly Dictionary<(string, string, bool), (double Ms, int N)> Items = new Dictionary<(string, string, bool), (double, int)>();

		public double Accounted;
	}

	public readonly struct Span : IDisposable
	{
		private readonly Frame? _f;

		internal Span(string lib, string op)
		{
			Collector current = _current;
			if (current == null)
			{
				_f = null;
				return;
			}
			_f = new Frame(lib, op);
			(_stack ?? (_stack = new Stack<Frame>())).Push(_f);
			if (Environment.CurrentManagedThreadId == current.Owner)
			{
				SetNow(current, new TraceNow(current.Node, lib, op, DateTime.UtcNow));
			}
		}

		public void Dispose()
		{
			if (_f == null)
			{
				return;
			}
			Stack<Frame> stack = _stack;
			if (stack.Count != 0 && stack.Peek() == _f)
			{
				stack.Pop();
				double totalMilliseconds = Stopwatch.GetElapsedTime(_f.Start).TotalMilliseconds;
				if (stack.Count > 0)
				{
					stack.Peek().Child += totalMilliseconds;
				}
				Record(_f.Lib, _f.Op, totalMilliseconds - _f.Child, 1, stack.Count == 0);
				Collector current = _current;
				if (current != null && Environment.CurrentManagedThreadId == current.Owner)
				{
					SetNow(current, (stack.Count > 0) ? new TraceNow(current.Node, stack.Peek().Lib, stack.Peek().Op, DateTime.UtcNow) : new TraceNow(current.Node, "EVEREST", "código propio del nodo", DateTime.UtcNow));
				}
			}
		}
	}

	public sealed class Scope : IDisposable
	{
		private readonly Collector _c;

		private readonly Collector? _prev;

		private readonly long _start = Stopwatch.GetTimestamp();

		private readonly string _what;

		public IReadOnlyList<TraceItem> Items { get; private set; } = Array.Empty<TraceItem>();

		public double Ms { get; private set; }

		internal Scope(string? node, string what)
		{
			_what = what;
			_prev = _current;
			_c = new Collector(node);
			_current = _c;
			SetNow(_c, new TraceNow(node, "EVEREST", what, DateTime.UtcNow));
		}

		public void Dispose()
		{
			if (_current != _c)
			{
				return;
			}
			Ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
			_current = _prev;
			SetNow(_c, null);
			List<TraceItem> list = new List<TraceItem>();
			lock (_c.Items)
			{
				foreach (var (tuple3, tuple4) in _c.Items)
				{
					var (lib, op, parallel) = tuple3;
					var (value, calls) = tuple4;
					list.Add(new TraceItem(lib, op, Math.Round(value, 2), calls, parallel));
				}
				double num = Ms - _c.Accounted;
				if (num > 0.05)
				{
					list.Add(new TraceItem("EVEREST", "código propio del nodo", Math.Round(num, 2), 1, Parallel: false));
				}
				lock (_totals)
				{
					(double, int) valueOrDefault = _totals.GetValueOrDefault("EVEREST");
					_totals["EVEREST"] = (valueOrDefault.Item1 + Math.Max(0.0, num), valueOrDefault.Item2);
				}
			}
			Items = list.OrderByDescending((TraceItem i) => i.Ms).ToList();
			lock (_log)
			{
				_log.AddLast(new TraceEvent(DateTime.UtcNow, _c.Node, _what, Math.Round(Ms, 1), Items));
				while (_log.Count > 400)
				{
					_log.RemoveFirst();
				}
			}
		}
	}

	[ThreadStatic]
	private static Stack<Frame>? _stack;

	private static readonly AsyncLocal<Collector?> _cur = new AsyncLocal<Collector>();

	private static readonly ConcurrentDictionary<Collector, TraceNow> _running = new ConcurrentDictionary<Collector, TraceNow>();

	private static readonly LinkedList<TraceEvent> _log = new LinkedList<TraceEvent>();

	private static readonly Dictionary<string, (double Ms, int N)> _totals = new Dictionary<string, (double, int)>();

	public const string Pico = "PicoGK";

	public const string Own = "EVEREST";

	public const string Bridge = "Puente Python";

	private static Collector? _current
	{
		get
		{
			return _cur.Value;
		}
		set
		{
			_cur.Value = value;
		}
	}

	public static IReadOnlyList<TraceNow> Running => _running.Values.OrderBy((TraceNow n) => n.StartedUtc).ToList();

	public static TraceNow? Now => Running.FirstOrDefault();

	private static void SetNow(Collector c, TraceNow? n)
	{
		if ((object)n == null)
		{
			_running.TryRemove(c, out TraceNow _);
		}
		else
		{
			_running[c] = n;
		}
	}

	public static IReadOnlyList<TraceEvent> Log(int max = 200)
	{
		lock (_log)
		{
			return _log.Skip(Math.Max(0, _log.Count - max)).ToList();
		}
	}

	public static IReadOnlyDictionary<string, (double Ms, int N)> Totals()
	{
		lock (_totals)
		{
			return new Dictionary<string, (double, int)>(_totals);
		}
	}

	public static Span Lib(string lib, string op)
	{
		return new Span(lib, op);
	}

	public static T Run<T>(string lib, string op, Func<T> f)
	{
		using (new Span(lib, op))
		{
			return f();
		}
	}

	public static void Run(string lib, string op, Action f)
	{
		using (new Span(lib, op))
		{
			f();
		}
	}

	public static void Add(string lib, string op, double ms, int calls)
	{
		if (_current != null && !(ms < 0.0))
		{
			Stack<Frame> stack = _stack;
			if (stack != null && stack.Count > 0)
			{
				stack.Peek().Child += ms;
			}
			Stack<Frame> stack2 = _stack;
			Record(lib, op, ms, calls, stack2 == null || stack2.Count <= 0);
		}
	}

	private static void Record(string lib, string op, double self, int n, bool top)
	{
		Collector current = _current;
		if (current == null)
		{
			return;
		}
		bool flag = Environment.CurrentManagedThreadId != current.Owner;
		lock (current.Items)
		{
			(string, string, bool) key = (lib, op, flag);
			(double, int) valueOrDefault = current.Items.GetValueOrDefault(key);
			current.Items[key] = (valueOrDefault.Item1 + self, valueOrDefault.Item2 + n);
			if (!flag)
			{
				current.Accounted += self;
			}
		}
		lock (_totals)
		{
			(double, int) valueOrDefault2 = _totals.GetValueOrDefault(lib);
			_totals[lib] = (valueOrDefault2.Item1 + Math.Max(0.0, self), valueOrDefault2.Item2 + n);
		}
	}

	public static Scope Begin(string? node, string what)
	{
		return new Scope(node, what);
	}
}
