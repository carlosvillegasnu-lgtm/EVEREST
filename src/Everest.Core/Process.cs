using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Everest.Core;

public enum StepStatus { Pending, InProgress, Ok, Fail }

public sealed class ProcessStep
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public StepStatus Status { get; set; } = StepStatus.Pending;
    public string? Note { get; set; }
    /// <summary>Id of the phase this sub-step belongs to; null for a top-level phase.</summary>
    public string? Parent { get; set; }
    /// <summary>True when the step works on the design graph.</summary>
    public bool HasGraph { get; set; }
}

/// <summary>
/// The development path of a part. Everything until the final part is Design (requirements, concept, geometry,
/// analysis, optimisation and adaptation to the manufacturing process), all on the same parametric graph.
/// </summary>
public sealed class ProcessMap
{
	public const int CurrentVersion = 2;

    public int Version { get; set; } = CurrentVersion;

    public List<ProcessStep> Steps { get; set; } = Default();

	public static List<ProcessStep> Default()
	{
		int num = 11;
		List<ProcessStep> list = new List<ProcessStep>(num);
		CollectionsMarshal.SetCount(list, num);
		Span<ProcessStep> span = CollectionsMarshal.AsSpan(list);
		span[0] = new ProcessStep
		{
			Id = "diseno",
			Name = "Diseño",
			Description = "De la idea a la pieza final, en un solo grafo paramétrico",
			HasGraph = true,
			Status = StepStatus.InProgress
		};
		span[1] = new ProcessStep
		{
			Id = "requisitos",
			Parent = "diseno",
			Name = "Requisitos",
			Description = "Función, cargas, entornos, interfaces y criterios de verificación",
			HasGraph = true
		};
		span[2] = new ProcessStep
		{
			Id = "concepto",
			Parent = "diseno",
			Name = "Concepto",
			Description = "Arquitectura, proceso y material",
			HasGraph = true
		};
		span[3] = new ProcessStep
		{
			Id = "geometria",
			Parent = "diseno",
			Name = "Geometría",
			Description = "Modelado paramétrico: B-rep, mallas, campos y lattices",
			HasGraph = true,
			Status = StepStatus.InProgress
		};
		span[4] = new ProcessStep
		{
			Id = "analisis",
			Parent = "diseno",
			Name = "Análisis",
			Description = "Masa, espesores, voladizos, estructural, térmico, fluido",
			HasGraph = true
		};
		span[5] = new ProcessStep
		{
			Id = "optimizacion",
			Parent = "diseno",
			Name = "Optimización",
			Description = "Topológica, barridos de parámetros, mejor variante",
			HasGraph = true
		};
		span[6] = new ProcessStep
		{
			Id = "proceso",
			Parent = "diseno",
			Name = "Adaptación al proceso",
			Description = "Demasías, compensación de distorsión, variantes por tecnología",
			HasGraph = true
		};
		span[7] = new ProcessStep
		{
			Id = "job",
			Name = "Preparación",
			Description = "Orientación, soportes, fichero de máquina"
		};
		span[8] = new ProcessStep
		{
			Id = "fabricacion",
			Name = "Fabricación",
			Description = "Impresión y postproceso"
		};
		span[9] = new ProcessStep
		{
			Id = "verificacion",
			Name = "Verificación",
			Description = "Inspección y ensayos"
		};
		span[10] = new ProcessStep
		{
			Id = "aprendizaje",
			Name = "Aprendizaje",
			Description = "Calibrar con lo medido"
		};
		return list;
	}


    /// <summary>Upgrades a map saved by an older version, keeping the status and notes of steps that still exist.</summary>
    public void Migrate()
    {
        if (Version >= CurrentVersion) return;
        var old = Steps.ToDictionary(s => s.Id);
        Steps = Default();
        foreach (var s in Steps)
            if (old.TryGetValue(s.Id, out var o)) { s.Status = o.Status; s.Note = o.Note; }
        if (old.TryGetValue("diseno", out var d) && d.Status == StepStatus.Ok)
        {
            // In v1 "diseño" was geometry only: carry that result to the geometry sub-step, the phase stays open.
            var geo = Steps.First(x => x.Id == "geometria");
            (geo.Status, geo.Note) = (d.Status, d.Note);
            var phase = Steps.First(x => x.Id == "diseno");
            (phase.Status, phase.Note) = (StepStatus.InProgress, null);
        }
        Version = CurrentVersion;
    }


    public string SetStatus(string id, StepStatus status, string? note)
    {
        var s = Steps.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException($"No existe el paso '{id}' (pasos: {string.Join(", ", Steps.Select(x => x.Id))})");
        s.Status = status;
        if (note is not null) s.Note = note;
        return $"Paso «{s.Name}» → {status}" + (note is null ? "" : $": {note}");
    }
}


/// <summary>Action log entry. Kind "action" is an edit; kind "message" is a message between the user and Sherpa.</summary>
public sealed record LogEntry(DateTimeOffset Time, string Actor, string Summary, string Kind = "action");
