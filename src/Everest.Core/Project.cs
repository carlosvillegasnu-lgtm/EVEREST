using System.Text.Json;

namespace Everest.Core;

/// <summary>A project: design graph, process map, undo history and action log, saved as plain files in a folder.</summary>
public sealed class Project
{
    readonly NodeRegistry _registry;
    readonly Stack<string> _undo = new(), _redo = new();
    public string Folder { get; }
    public DesignGraph Graph { get; private set; } = new();
    public ProcessMap Process { get; private set; } = new();
    public List<LogEntry> Log { get; } = new();
    public long Revision { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public Project(string folder, NodeRegistry registry)
    {
        Folder = folder;
        _registry = registry;
        Directory.CreateDirectory(folder);
        var gp = Path.Combine(folder, "graph.json");
        if (File.Exists(gp)) Graph = DesignGraph.FromJson(File.ReadAllText(gp));
        var pp = Path.Combine(folder, "process.json");
        if (File.Exists(pp))
        {
            var raw = File.ReadAllText(pp);
            Process = JsonSerializer.Deserialize<ProcessMap>(raw, DesignGraph.Json)!;
            if (!raw.Contains("\"version\"")) Process.Version = 1;
            Process.Migrate();
        }
        var lp = Path.Combine(folder, "registro.jsonl");
        if (File.Exists(lp))
            foreach (var line in File.ReadLines(lp).TakeLast(400))
                try { Log.Add(JsonSerializer.Deserialize<LogEntry>(line, DesignGraph.Json)!); } catch { }
    }

    /// <summary>Applies a batch atomically: either every op succeeds or the graph is left untouched.</summary>
    public IReadOnlyList<string> Apply(IEnumerable<GraphOp> ops, string actor)
    {
        var before = Graph.ToJson();
        var work = Graph.Clone();
        var opList = ops.ToList();
        // Messages do not touch the design: log them without an undo step.
        if (opList.Count > 0 && opList.All(o => o is MessageOp))
        {
            foreach (MessageOp m in opList) Write(new LogEntry(DateTimeOffset.Now, actor, m.Text.Trim(), "message"));
            return opList.Select(o => "Mensaje registrado").ToList();
        }
        var lines = new List<string>();
        foreach (var op in opList)
            if (op is MessageOp m) Write(new LogEntry(DateTimeOffset.Now, actor, m.Text.Trim(), "message"));
            else lines.Add(op.Apply(work, _registry));
        if (lines.Count == 0) return lines;
        Graph = work;
        _undo.Push(before);
        _redo.Clear();
        Commit(actor, lines);
        return lines;
    }

    public string Undo(string actor)
    {
        if (_undo.Count == 0) throw new InvalidOperationException("No hay nada que deshacer");
        _redo.Push(Graph.ToJson());
        Graph = DesignGraph.FromJson(_undo.Pop());
        Commit(actor, ["Deshace el último cambio"]);
        return "Deshecho";
    }

    public string Redo(string actor)
    {
        if (_redo.Count == 0) throw new InvalidOperationException("No hay nada que rehacer");
        _undo.Push(Graph.ToJson());
        Graph = DesignGraph.FromJson(_redo.Pop());
        Commit(actor, ["Rehace el cambio"]);
        return "Rehecho";
    }

    public string SetStep(string id, StepStatus status, string? note, string actor)
    {
        var line = Process.SetStatus(id, status, note);
        Commit(actor, [line]);
        return line;
    }

    void Write(LogEntry e)
    {
        if (e.Kind == "message") Revision++;
        Log.Add(e);
        File.AppendAllText(Path.Combine(Folder, "registro.jsonl"), JsonSerializer.Serialize(e, DesignGraph.Json).ReplaceLineEndings("") + Environment.NewLine);
    }

    /// <summary>Writes the graph and process files now (a new project exists on disk before its first edit).</summary>
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "graph.json"), Graph.ToJson());
        File.WriteAllText(Path.Combine(Folder, "process.json"), JsonSerializer.Serialize(Process, DesignGraph.Json));
    }

    void Commit(string actor, IEnumerable<string> lines)
    {
        Revision++;
        var now = DateTimeOffset.Now;
        foreach (var l in lines) Write(new LogEntry(now, actor, l));
        File.WriteAllText(Path.Combine(Folder, "graph.json"), Graph.ToJson());
        File.WriteAllText(Path.Combine(Folder, "process.json"), JsonSerializer.Serialize(Process, DesignGraph.Json));
    }
}
