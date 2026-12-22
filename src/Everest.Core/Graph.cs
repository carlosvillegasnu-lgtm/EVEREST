using System.Text.Json;
using System.Text.Json.Serialization;

namespace Everest.Core;

public sealed class NodeInstance
{
    public required string Id { get; set; }
    public required string Type { get; set; }
    public string? Label { get; set; }
    /// <summary>Design stage the node belongs to (requisitos, concepto, geometria, analisis, optimizacion, proceso).</summary>
    public string? Group { get; set; }
    public Dictionary<string, double> Params { get; set; } = new();
    public Dictionary<string, string>? Texts { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
}

public sealed record Link(string FromNode, string FromPort, string ToNode, string ToPort);

/// <summary>A named block of nodes on the canvas. Presentation only: it never changes any result.</summary>
public sealed class Frame
{
    public required string Id { get; set; }
    public required string Label { get; set; }
    public List<string> Nodes { get; set; } = new();
    public bool Collapsed { get; set; }
}

/// <summary>The parametric recipe of a part. Geometry is never stored, only recomputed from this.</summary>
public sealed class DesignGraph
{
    public List<NodeInstance> Nodes { get; set; } = new();
    public List<Link> Links { get; set; } = new();
    public List<Frame> Frames { get; set; } = new();
    public List<Requirement> Requirements { get; set; } = new();
    /// <summary>Node shown in the viewer.</summary>
    public string? Display { get; set; }
    /// <summary>Global settings that affect every result (for example voxel size).</summary>
    public Dictionary<string, string> Settings { get; set; } = new() { ["voxel_mm"] = "0.3" };

    public NodeInstance? Find(string id) => Nodes.FirstOrDefault(n => n.Id == id);
    public NodeInstance Get(string id) => Find(id) ?? throw new KeyNotFoundException($"No existe el nodo '{id}'");

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static DesignGraph FromJson(string json) => JsonSerializer.Deserialize<DesignGraph>(json, Json)!;
    public DesignGraph Clone() => FromJson(ToJson());

    /// <summary>Topological order; throws if there is a cycle.</summary>
    public List<NodeInstance> TopologicalOrder()
    {
        var indeg = Nodes.ToDictionary(n => n.Id, _ => 0);
        foreach (var l in Links) if (indeg.ContainsKey(l.ToNode)) indeg[l.ToNode]++;
        var queue = new Queue<string>(Nodes.Where(n => indeg[n.Id] == 0).Select(n => n.Id));
        var order = new List<NodeInstance>();
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            order.Add(Get(id));
            foreach (var l in Links.Where(l => l.FromNode == id))
                if (--indeg[l.ToNode] == 0) queue.Enqueue(l.ToNode);
        }
        if (order.Count != Nodes.Count) throw new InvalidOperationException("El grafo tiene un ciclo");
        return order;
    }
}
