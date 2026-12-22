using System;
using System.Collections.Generic;
using System.Threading;

namespace Everest.Core;

public sealed record ParamDef(string Name, string Label, ParamKind Kind, double Default,
    double? Min = null, double? Max = null, string? Help = null, string? DefaultText = null,
    IReadOnlyList<ParamOption>? Options = null);

/// <summary>One choice of a text parameter with a closed list of values.</summary>
public sealed record ParamOption(string Value, string Label);

public sealed record PortDef(string Name, string Label, string DataType, bool Optional = false);

/// <summary>Values flowing into a node evaluation.</summary>
public sealed class NodeInputs(IReadOnlyDictionary<string, double> parameters, IReadOnlyDictionary<string, object> ports,
    IReadOnlyDictionary<string, string>? texts = null)
{
    public IReadOnlyDictionary<string, string> Texts { get; } = texts ?? new Dictionary<string, string>();
    public string T(string name) => Texts.TryGetValue(name, out var v) ? v : "";
    public IReadOnlyDictionary<string, double> Params { get; } = parameters;
    public IReadOnlyDictionary<string, object> Ports { get; } = ports;
    public double P(string name) => Params[name];
    public T Port<T>(string name) => (T)Ports[name];
    public bool Has(string name) => Ports.ContainsKey(name);
    public T? Opt<T>(string name) where T : class => Ports.TryGetValue(name, out var v) ? (T)v : null;
}

/// <summary>Result of one node: output values by port plus scalar metrics shown to the user (volume, mass…).</summary>
public sealed class NodeOutputs
{
    public Dictionary<string, object> Values { get; } = new();
    public Dictionary<string, double> Metrics { get; } = new();
}

/// <summary>Shared state for one evaluation: settings that affect every node (included in every hash) and the kernel.</summary>
/// <summary>
/// Cancellation of the evaluation in progress, visible to long computations inside a node (parallel field loops, the
/// compute engine) so a new edit or the Stop button does not wait for them to finish.
/// </summary>
public static class EvalCancel
{
	private static readonly AsyncLocal<CancellationToken> _c = new AsyncLocal<CancellationToken>();

	public static CancellationToken Current
	{
		get
		{
			return _c.Value;
		}
		set
		{
			_c.Value = value;
		}
	}

    public static void Check() => Current.ThrowIfCancellationRequested();
}


public sealed class EvalContext(IReadOnlyDictionary<string, string> settings, object? kernel)
{
    public IReadOnlyDictionary<string, string> Settings { get; } = settings;
    public object? Kernel { get; } = kernel;
    public T KernelAs<T>() => (T)(Kernel ?? throw new InvalidOperationException("Sin núcleo geométrico"));
}

/// <summary>A deterministic operation. Same parameters and inputs must give the same outputs.</summary>
public abstract class NodeType
{

    public abstract string Id { get; }

    public abstract string Label { get; }

    public abstract string Category { get; }

    public abstract string Description { get; }

    /// <summary>Bump when the algorithm changes so cached results are invalidated.</summary>
    public virtual int Version => 1;

    public virtual IReadOnlyList<ParamDef> Params => [];

    public virtual IReadOnlyList<PortDef> Inputs => [];

    public virtual IReadOnlyList<PortDef> Outputs => [];

    /// <summary>Design stage a new node of this type goes to when none is given.</summary>
    public virtual string DefaultGroup => "geometria";

    /// <summary>Settings the result depends on beyond the geometric ones (e.g. "material" for a simulation).</summary>
    public virtual IReadOnlyList<string> UsesSettings => [];

	public virtual bool Heavy => false;

    public abstract NodeOutputs Evaluate(EvalContext ctx, NodeInputs inputs);


    /// <summary>Extra content for the cache key, e.g. the hash of an external file, so that a changed file is recomputed.</summary>
    public virtual string ExtraKey(NodeInputs inputs) => "";
}


/// <summary>Which outputs can feed which inputs. "part" accepts any body (voxel or exact B-rep) as it is;
/// an exact B-rep feeding a voxel input is converted on the way (and the conversion is cached).</summary>
public static class PortTypes
{
    public const string Solid = "solid", Brep = "brep", Part = "part", Surface = "surface", Field = "field";
    /// <summary>Build preparation: a machine with its material and process values, a build plate with parts and supports, sliced layers.</summary>
    public const string Machine = "machine", Build = "build", Layers = "layers";

    public static bool CanFeed(string from, string to) =>
        from == to || (to == Part && from is Solid or Brep) || (from == Brep && to == Solid);
}

public sealed class NodeRegistry
{
	private readonly Dictionary<string, NodeType> _types = new Dictionary<string, NodeType>();

	private readonly Dictionary<string, (string twin, bool exact)> _twins = new Dictionary<string, (string, bool)>();

    /// <summary>Converts a value for an input of another data type (set by the geometry module).</summary>
    public Func<object, string, EvalContext, object>? Converter { get; set; }

    public IEnumerable<NodeType> All => _types.Values;

    public void Add(NodeType t) => _types.Add(t.Id, t);

	public void Pair(string exact, string voxel)
	{
		_twins[exact] = (voxel, true);
		_twins[voxel] = (exact, false);
	}

	public string? Twin(string id)
	{
		if (!_twins.TryGetValue(id, out (string, bool) value))
		{
			return null;
		}
		return value.Item1;
	}

	public string? EngineOf(string id)
	{
		if (!_twins.TryGetValue(id, out (string, bool) value))
		{
			return null;
		}
		if (!value.Item2)
		{
			return "voxel";
		}
		return "exacto";
	}

    public NodeType Get(string id) => _types.TryGetValue(id, out var t) ? t
        : throw new KeyNotFoundException($"Tipo de nodo desconocido: '{id}'");

    public bool Has(string id) => _types.ContainsKey(id);
}

