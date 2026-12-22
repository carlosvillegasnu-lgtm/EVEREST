using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Everest.Geometry;

public sealed class EnginePool : IDisposable
{
	public const int Max = 2;

	private readonly List<Engine> _engines = [new Engine()];

	private readonly object _gate = new();

	public string State
	{
		get
		{
			lock (_gate)
			{
				return _engines.Any((Engine e) => e.State == "calculando") ? "calculando" : _engines[0].State;
			}
		}
	}

	public string? LastError
	{
		get
		{
			lock (_gate)
			{
				return _engines.Select((Engine e) => e.LastError).LastOrDefault((string e) => e != null);
			}
		}
	}

	public int Running
	{
		get
		{
			lock (_gate)
			{
				return Enumerable.Count(_engines, (Engine e) => e.State != "parado");
			}
		}
	}

	public JsonElement Call(string cmd, object? args = null, TimeSpan? timeout = null)
	{
		Engine engine;
		lock (_gate)
		{
			engine = _engines.FirstOrDefault((Engine x) => Monitor.TryEnter(x.Busy)) ?? ((_engines.Count < 2) ? Add() : _engines[0]);
			if (!Monitor.IsEntered(engine.Busy))
			{
				Monitor.Exit(_gate);
				try
				{
					Monitor.Enter(engine.Busy);
				}
				finally
				{
					Monitor.Enter(_gate);
				}
			}
		}
		try
		{
			return engine.Call(cmd, args, timeout);
		}
		finally
		{
			Monitor.Exit(engine.Busy);
		}
	}

	private Engine Add()
	{
		Engine engine = new Engine();
		Monitor.Enter(engine.Busy);
		_engines.Add(engine);
		return engine;
	}

	public void Dispose()
	{
		lock (_gate)
		{
			foreach (Engine engine in _engines)
			{
				engine.Dispose();
			}
		}
	}
}
