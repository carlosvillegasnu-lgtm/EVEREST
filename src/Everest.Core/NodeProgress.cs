using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Everest.Core;

public sealed class NodeProgress(string node)
{
	private static readonly AsyncLocal<NodeProgress?> _c = new AsyncLocal<NodeProgress>();

	private static readonly ConcurrentDictionary<string, NodeProgress> _all = new ConcurrentDictionary<string, NodeProgress>();

	public static NodeProgress? Current
	{
		get
		{
			return _c.Value;
		}
		set
		{
			NodeProgress value2 = _c.Value;
			if (value2 != null)
			{
				_all.TryRemove(new KeyValuePair<string, NodeProgress>(value2.Node, value2));
			}
			_c.Value = value;
			if (value != null)
			{
				_all[value.Node] = value;
			}
		}
	}

	public static IReadOnlyCollection<NodeProgress> All => _all.Values.ToList();

	public string Node { get; } = node;

	public string? Text { get; private set; }

	public double Fraction { get; private set; }

	public string? Live { get; private set; }

	public int Version { get; private set; }

	public static event Action<NodeProgress>? Reported;

	public static NodeProgress? Of(string node)
	{
		return _all.GetValueOrDefault(node);
	}

	public void Report(string text, double fraction, string? live = null)
	{
		Text = text;
		Fraction = fraction;
		if (live != null)
		{
			Live = live;
		}
		Version++;
		Reported?.Invoke(this);
	}
}
