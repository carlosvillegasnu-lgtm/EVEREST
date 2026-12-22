using System.Globalization;

namespace Everest.Core;

/// <summary>A design requirement: a metric of one node compared against a value. Checked after every evaluation.</summary>
public sealed class Requirement
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Node { get; set; }
    public required string Metric { get; set; }
    /// <summary>"<=", ">=" or "=" (equal within tolerance).</summary>
    public string Criterion { get; set; } = "<=";
    public double Value { get; set; }
    public double Tolerance { get; set; }
}

public sealed record MetricDef(string Id, string Label, string Unit);

public sealed record RequirementResult(string Id, string Name, string Node, string Metric, string Criterion, double Target,
    double? Actual, bool? Pass, string Unit, string? Problem);

public static class RequirementEngine
{
    public static readonly IReadOnlyList<MetricDef> Metrics =
    [
        new("mass_g", "Masa", "g"),
        new("volume_mm3", "Volumen", "mm³"),
        new("size_x_mm", "Tamaño X", "mm"),
        new("size_y_mm", "Tamaño Y", "mm"),
        new("size_z_mm", "Altura Z", "mm"),
        new("overhang_area_mm2", "Área en voladizo", "mm²"),
        new("overhang_pct", "Superficie en voladizo", "%"),
        new("thin_volume_mm3", "Volumen con pared fina", "mm³"),
        new("max_von_mises_mpa", "Tensión de Von Mises máxima", "MPa"),
        new("safety_factor", "Coeficiente de seguridad a fluencia", ""),
        new("max_displacement_mm", "Desplazamiento máximo", "mm"),
        new("freq_1_hz", "Primera frecuencia propia", "Hz"),
        new("support_volume_mm3", "Volumen de soporte", "mm³"),
        new("support_contact_mm2", "Contacto de soportes", "mm²"),
        new("build_time_h", "Tiempo de construcción", "h"),
        new("build_height_mm", "Altura de construcción", "mm"),
        new("max_recoater_rise_mm", "Elevación frente a la rasqueta", "mm"),
        new("max_residual_stress_mpa", "Tensión residual máxima", "MPa"),
        new("heat_risk_pct", "Volumen con riesgo de calor", "%"),
        new("deviation_after_mm", "Desviación tras predeformar", "mm"),
    ];

    /// <summary>Adds metrics derived from settings (mass from volume and material) without recomputing geometry.</summary>
    public static Dictionary<string, double> WithDerived(IReadOnlyDictionary<string, double> metrics, Material m)
    {
        var d = new Dictionary<string, double>(metrics);
        if (metrics.TryGetValue("volume_mm3", out var v)) d["mass_g"] = Math.Round(v / 1000.0 * m.Density, 2);
        return d;
    }

    public static List<RequirementResult> Check(DesignGraph g, EvalReport? report)
    {
        var mat = Materials.For(g);
        var list = new List<RequirementResult>();
        foreach (var r in g.Requirements)
        {
            var def = Metrics.FirstOrDefault(m => m.Id == r.Metric);
            var unit = def?.Unit ?? "";
            var res = report?.For(r.Node);
            string? problem = null; double? actual = null; bool? pass = null;
            if (g.Find(r.Node) is null) problem = $"El nodo «{r.Node}» ya no existe";
            else if (res is null) problem = "Aún sin evaluar";
            else if (res.Status is not (NodeStatus.Computed or NodeStatus.Cached)) problem = res.Error ?? "El nodo no tiene resultado";
            else if (!WithDerived(res.Metrics, mat).TryGetValue(r.Metric, out var a)) problem = $"El nodo no da la métrica «{def?.Label ?? r.Metric}»";
            else
            {
                actual = a;
                pass = r.Criterion switch
                {
                    "<=" => a <= r.Value + 1e-9,
                    ">=" => a >= r.Value - 1e-9,
                    "=" => Math.Abs(a - r.Value) <= Math.Max(r.Tolerance, 1e-9),
                    _ => null,
                };
            }
            list.Add(new RequirementResult(r.Id, r.Name, r.Node, r.Metric, r.Criterion, r.Value, actual, pass, unit, problem));
        }
        return list;
    }

    public static string Describe(Requirement r)
    {
        var def = Metrics.FirstOrDefault(m => m.Id == r.Metric);
        return $"{def?.Label ?? r.Metric} de '{r.Node}' {r.Criterion} {r.Value.ToString("0.###", CultureInfo.InvariantCulture)} {def?.Unit}";
    }
}
