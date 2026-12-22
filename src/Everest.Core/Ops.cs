using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Everest.Core;

/// <summary>An edit to the design graph. The interface and Sherpa use exactly the same operations.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(AddNodeOp), "add_node")]
[JsonDerivedType(typeof(SetParamsOp), "set_params")]
[JsonDerivedType(typeof(RemoveNodeOp), "remove_node")]
[JsonDerivedType(typeof(ConnectOp), "connect")]
[JsonDerivedType(typeof(DisconnectOp), "disconnect")]
[JsonDerivedType(typeof(SetEngineOp), "set_engine")]
[JsonDerivedType(typeof(MoveNodeOp), "move_node")]
[JsonDerivedType(typeof(RenameNodeOp), "rename_node")]
[JsonDerivedType(typeof(SetDisplayOp), "set_display")]
[JsonDerivedType(typeof(SetSettingOp), "set_setting")]
[JsonDerivedType(typeof(SetGroupOp), "set_group")]
[JsonDerivedType(typeof(MessageOp), "message")]
[JsonDerivedType(typeof(AddFrameOp), "add_frame")]
[JsonDerivedType(typeof(UpdateFrameOp), "update_frame")]
[JsonDerivedType(typeof(RemoveFrameOp), "remove_frame")]
[JsonDerivedType(typeof(AddRequirementOp), "add_requirement")]
[JsonDerivedType(typeof(UpdateRequirementOp), "update_requirement")]
[JsonDerivedType(typeof(RemoveRequirementOp), "remove_requirement")]
public abstract record GraphOp
{

    /// <summary>Applies the edit and returns a one-line description for the action log.</summary>
    public abstract string Apply(DesignGraph g, NodeRegistry reg);


    protected static Dictionary<string, double> ParseParams(NodeType t, Dictionary<string, JsonElement>? values) => ParseParams(t, values, out _);


    protected static Dictionary<string, double> ParseParams(NodeType t, Dictionary<string, JsonElement>? values, out Dictionary<string, string> texts)
    {
        var result = new Dictionary<string, double>();
        texts = new Dictionary<string, string>();
        if (values is null) return result;
        foreach (var (name, raw) in values)
        {
            var def = t.Params.FirstOrDefault(p => p.Name == name)
                ?? throw new ArgumentException($"El nodo '{t.Label}' no tiene el parámetro '{name}' (tiene: {string.Join(", ", t.Params.Select(p => p.Name))})");
            if (def.Kind == ParamKind.Text)
            {
                var text = raw.ValueKind == JsonValueKind.String ? raw.GetString() ?? "" : raw.ToString();
                if (def.Options is { } opts && !opts.Any(o => o.Value == text))
                    throw new ArgumentException($"{def.Label}: «{text}» no es una opción válida (opciones: {string.Join(", ", opts.Select(o => o.Value))})");
                texts[name] = text;
                continue;
            }
            var v = Units.Parse(raw, def.Kind);
            if (def.Kind == ParamKind.Integer) v = Math.Round(v);
            if (def.Min is { } min && v < min) throw new ArgumentOutOfRangeException(name, $"{def.Label}: {v} es menor que el mínimo {min}");
            if (def.Max is { } max && v > max) throw new ArgumentOutOfRangeException(name, $"{def.Label}: {v} es mayor que el máximo {max}");
            result[name] = v;
        }
        return result;
    }


    protected static string Describe(NodeType t, Dictionary<string, double> values, Dictionary<string, string>? texts = null) =>
        string.Join(", ", values.Select(kv => $"{kv.Key}={Units.Format(kv.Value, t.Params.First(p => p.Name == kv.Key).Kind)}")
            .Concat((texts ?? new()).Select(kv => $"{kv.Key}=«{Path.GetFileName(kv.Value)}»")));
}


public sealed record AddNodeOp(string Type, string? Id = null, string? Label = null,
    Dictionary<string, JsonElement>? Params = null, double? X = null, double? Y = null, string? Group = null) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var t = reg.Get(Type);
        var id = Id ?? NextId(g, t.Id.Split('.').Last());
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9_-]{1,40}$"))
            throw new ArgumentException($"Id no válido '{id}': usa minúsculas, números, '-' o '_'");
        if (g.Find(id) is not null) throw new ArgumentException($"Ya existe un nodo con id '{id}'");
        var values = t.Params.Where(p => p.Kind != ParamKind.Text).ToDictionary(p => p.Name, p => p.Default);
        var given = ParseParams(t, Params, out var texts);
        foreach (var kv in given) values[kv.Key] = kv.Value;
        var allTexts = t.Params.Where(p => p.Kind == ParamKind.Text).ToDictionary(p => p.Name, p => p.DefaultText ?? "");
        foreach (var kv in texts) allTexts[kv.Key] = kv.Value;
        var (x, y) = (X ?? 80 + 240 * g.Nodes.Count % 1200, Y ?? 80 + 160 * (g.Nodes.Count / 5));
        g.Nodes.Add(new NodeInstance { Id = id, Type = t.Id, Label = Label, Group = Group ?? t.DefaultGroup, Params = values, Texts = allTexts.Count > 0 ? allTexts : null, X = x, Y = y });
        g.Display ??= id;
        return $"Añade {t.Label} '{id}'" + (given.Count + texts.Count > 0 ? $" ({Describe(t, given, texts)})" : "");
    }

    static string NextId(DesignGraph g, string stem)
    {
        for (int i = 1; ; i++) if (g.Find($"{stem}{i}") is null) return $"{stem}{i}";
    }
}

public sealed record SetParamsOp(string Node, Dictionary<string, JsonElement> Params) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var n = g.Get(Node);
        var t = reg.Get(n.Type);
        var values = ParseParams(t, Params, out var texts);
        foreach (var kv in values) n.Params[kv.Key] = kv.Value;
        if (texts.Count > 0) { n.Texts ??= new(); foreach (var kv in texts) n.Texts[kv.Key] = kv.Value; }
        return $"Cambia '{Node}': {Describe(t, values, texts)}";
    }
}

public sealed record RemoveNodeOp(string Node) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var n = g.Get(Node);
        g.Nodes.Remove(n);
        g.Links.RemoveAll(l => l.FromNode == Node || l.ToNode == Node);
        foreach (var f in g.Frames) f.Nodes.Remove(Node);
        g.Frames.RemoveAll(f => f.Nodes.Count == 0);
        if (g.Display == Node) g.Display = g.Nodes.LastOrDefault()?.Id;
        return $"Elimina '{Node}'";
    }
}

public sealed record ConnectOp(string From, string To, string ToPort, string FromPort = "out") : GraphOp
{
	public override string Apply(DesignGraph g, NodeRegistry reg)
	{
		NodeType nodeType = reg.Get(g.Get(From).Type);
		NodeType nodeType2 = reg.Get(g.Get(To).Type);
		PortDef inPort = nodeType2.Inputs.FirstOrDefault((PortDef p) => p.Name == ToPort) ?? throw new ArgumentException($"'{To}' no tiene la entrada '{ToPort}' (tiene: {string.Join(", ", nodeType2.Inputs.Select((PortDef p) => p.Name))})");
		PortDef portDef = nodeType.Outputs.FirstOrDefault((PortDef p) => p.Name == FromPort) ?? ((FromPort == "out") ? nodeType.Outputs.FirstOrDefault((PortDef p) => PortTypes.CanFeed(p.DataType, inPort.DataType)) : null) ?? throw new ArgumentException($"'{From}' no tiene la salida '{FromPort}' (tiene: {string.Join(", ", nodeType.Outputs.Select((PortDef p) => p.Name))})");
		string name = portDef.Name;
		if (!PortTypes.CanFeed(portDef.DataType, inPort.DataType) && inPort.DataType == "brep" && portDef.DataType == "solid")
		{
			string text = reg.Twin(nodeType2.Id);
			if (text != null && reg.Get(text).Inputs.Any((PortDef p) => p.Name == ToPort))
			{
				List<(NodeInstance, string, Dictionary<string, double>, Dictionary<string, string>)> list = g.Nodes.Select((NodeInstance n) => (n: n, Type: n.Type, Params: n.Params, Texts: n.Texts)).ToList();
				List<Link> links = g.Links.ToList();
				try
				{
					SetEngineOp.Switch(g, reg, To, text);
					return Apply(g, reg) + "; '" + To + "' pasa a vóxel";
				}
				catch
				{
					foreach (var item5 in list)
					{
						NodeInstance item = item5.Item1;
						string item2 = item5.Item2;
						Dictionary<string, double> item3 = item5.Item3;
						Dictionary<string, string> item4 = item5.Item4;
						NodeInstance nodeInstance = item;
						NodeInstance nodeInstance2 = item;
						string type = item2;
						Dictionary<string, double> dictionary = item3;
						Dictionary<string, string> texts = item4;
						nodeInstance.Type = type;
						nodeInstance2.Params = dictionary;
						item.Texts = texts;
					}
					g.Links = links;
					throw;
				}
			}
		}
		if (!PortTypes.CanFeed(portDef.DataType, inPort.DataType))
		{
			throw new ArgumentException("Tipos incompatibles: " + portDef.DataType + " → " + inPort.DataType);
		}
		if (From == To)
		{
			throw new ArgumentException("Un nodo no puede conectarse a sí mismo");
		}
		List<Link> links2 = g.Links.ToList();
		g.Links.RemoveAll((Link l) => l.ToNode == To && l.ToPort == ToPort);
		g.Links.Add(new Link(From, name, To, ToPort));
		try
		{
			g.TopologicalOrder();
		}
		catch
		{
			g.Links = links2;
			throw new ArgumentException($"Conectar '{From}' con '{To}' crearía un ciclo");
		}
		return $"Conecta '{From}'.{name} → '{To}'.{ToPort}";
	}
}


public sealed record DisconnectOp(string To, string ToPort) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var n = g.Links.RemoveAll(l => l.ToNode == To && l.ToPort == ToPort);
        if (n == 0) throw new ArgumentException($"'{To}'.{ToPort} no está conectado");
        return $"Desconecta '{To}'.{ToPort}";
    }
}

public sealed record MoveNodeOp(string Node, double X, double Y) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var n = g.Get(Node);
        (n.X, n.Y) = (X, Y);
        return $"Mueve '{Node}'";
    }
}

public sealed record RenameNodeOp(string Node, string Label) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        g.Get(Node).Label = Label;
        return $"Renombra '{Node}' a «{Label}»";
    }
}

public sealed record SetDisplayOp(string Node) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        g.Get(Node);
        g.Display = Node;
        return $"Muestra '{Node}' en el visor";
    }
}

public sealed record SetSettingOp(string Key, string Value) : GraphOp
{
    static readonly HashSet<string> Known = ["voxel_mm", "material"];
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        if (!Known.Contains(Key)) throw new ArgumentException($"Ajuste desconocido '{Key}'");
        if (Key == "voxel_mm")
        {
            var v = Units.Parse(Value, ParamKind.Length);
            if (v < 0.05 || v > 5) throw new ArgumentOutOfRangeException(Key, "El tamaño de vóxel debe estar entre 0,05 y 5 mm");
            g.Settings[Key] = v.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return $"Tamaño de vóxel = {v} mm";
        }
        if (Key == "material")
        {
            var m = Materials.Get(Value);
            g.Settings[Key] = m.Id;
            return $"Material = {m.Name} ({m.Density.ToString(System.Globalization.CultureInfo.InvariantCulture)} g/cm³)";
        }
        g.Settings[Key] = Value;
        return $"Ajuste {Key} = {Value}";
    }
}

/// <summary>Assigns nodes to a design stage group (requisitos, concepto, geometria, analisis, optimizacion, proceso).</summary>
public sealed record SetGroupOp(string Group, List<string> Nodes) : GraphOp
{
    public static readonly string[] Groups = ["requisitos", "concepto", "geometria", "analisis", "optimizacion", "proceso"];
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        if (!Groups.Contains(Group)) throw new ArgumentException($"Grupo desconocido '{Group}' (grupos: {string.Join(", ", Groups)})");
        foreach (var id in Nodes) g.Get(id).Group = Group;
        return $"Agrupa {string.Join(", ", Nodes.Select(n => $"'{n}'"))} en «{Group}»";
    }
}

/// <summary>A message in the Sherpa panel. It is logged, never changes the design and has no undo step.</summary>
public sealed record MessageOp(string Text) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg) => Text;
}

/// <summary>Groups nodes into a named block. A node belongs to at most one block.</summary>
public sealed record AddFrameOp(string Label, List<string> Nodes, string? Id = null) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        if (Nodes.Count == 0) throw new ArgumentException("Un bloque necesita al menos un nodo");
        foreach (var n in Nodes) g.Get(n);
        foreach (var f in g.Frames) f.Nodes.RemoveAll(Nodes.Contains);
        g.Frames.RemoveAll(f => f.Nodes.Count == 0);
        var id = Id ?? Enumerable.Range(1, 999).Select(i => $"bloque{i}").First(x => g.Frames.All(f => f.Id != x));
        if (g.Frames.Any(f => f.Id == id)) throw new ArgumentException($"Ya existe el bloque '{id}'");
        g.Frames.Add(new Frame { Id = id, Label = Label.Trim().Length > 0 ? Label.Trim() : "Bloque", Nodes = Nodes.Distinct().ToList() });
        return $"Agrupa {Nodes.Count} nodos en el bloque «{Label}»";
    }
}

public sealed record UpdateFrameOp(string Id, string? Label = null, bool? Collapsed = null, List<string>? Nodes = null) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var f = g.Frames.FirstOrDefault(x => x.Id == Id) ?? throw new KeyNotFoundException($"No existe el bloque '{Id}'");
        if (Label is not null) f.Label = Label;
        if (Collapsed is not null) f.Collapsed = Collapsed.Value;
        if (Nodes is not null) { foreach (var n in Nodes) g.Get(n); f.Nodes = Nodes.Distinct().ToList(); }
        return Collapsed is { } c ? $"{(c ? "Pliega" : "Despliega")} el bloque «{f.Label}»" : $"Actualiza el bloque «{f.Label}»";
    }
}

public sealed record RemoveFrameOp(string Id) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var f = g.Frames.FirstOrDefault(x => x.Id == Id) ?? throw new KeyNotFoundException($"No existe el bloque '{Id}'");
        g.Frames.Remove(f);
        return $"Deshace el bloque «{f.Label}» (los nodos se mantienen)";
    }
}

public sealed record AddRequirementOp(string Name, string Node, string Metric, string Criterion, double Value, double Tolerance = 0, string? Id = null) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        g.Get(Node);
        if (RequirementEngine.Metrics.All(m => m.Id != Metric))
            throw new ArgumentException($"Métrica desconocida «{Metric}» (métricas: {string.Join(", ", RequirementEngine.Metrics.Select(m => m.Id))})");
        if (Criterion is not ("<=" or ">=" or "=")) throw new ArgumentException("El criterio debe ser <=, >= o =");
        var id = Id ?? Enumerable.Range(1, 999).Select(i => $"req{i}").First(x => g.Requirements.All(r => r.Id != x));
        if (g.Requirements.Any(r => r.Id == id)) throw new ArgumentException($"Ya existe el requisito '{id}'");
        var r = new Requirement { Id = id, Name = Name.Trim().Length > 0 ? Name.Trim() : id, Node = Node, Metric = Metric, Criterion = Criterion, Value = Value, Tolerance = Tolerance };
        g.Requirements.Add(r);
        return $"Añade requisito «{r.Name}»: {RequirementEngine.Describe(r)}";
    }
}

public sealed record UpdateRequirementOp(string Id, string? Name = null, string? Node = null, string? Metric = null, string? Criterion = null, double? Value = null, double? Tolerance = null) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var r = g.Requirements.FirstOrDefault(x => x.Id == Id) ?? throw new KeyNotFoundException($"No existe el requisito '{Id}'");
        if (Node is not null) { g.Get(Node); r.Node = Node; }
        if (Metric is not null)
        {
            if (RequirementEngine.Metrics.All(m => m.Id != Metric)) throw new ArgumentException($"Métrica desconocida «{Metric}»");
            r.Metric = Metric;
        }
        if (Criterion is not null) { if (Criterion is not ("<=" or ">=" or "=")) throw new ArgumentException("El criterio debe ser <=, >= o ="); r.Criterion = Criterion; }
        if (Name is not null) r.Name = Name;
        if (Value is not null) r.Value = Value.Value;
        if (Tolerance is not null) r.Tolerance = Tolerance.Value;
        return $"Cambia requisito «{r.Name}»: {RequirementEngine.Describe(r)}";
    }
}

public sealed record RemoveRequirementOp(string Id) : GraphOp
{
    public override string Apply(DesignGraph g, NodeRegistry reg)
    {
        var r = g.Requirements.FirstOrDefault(x => x.Id == Id) ?? throw new KeyNotFoundException($"No existe el requisito '{Id}'");
        g.Requirements.Remove(r);
        return $"Elimina requisito «{r.Name}»";
    }
}
