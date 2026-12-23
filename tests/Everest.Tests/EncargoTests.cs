using System.Text.Json;
using Everest.Core;
using Everest.Geometry;
using Xunit;

namespace Everest.Tests;

/// <summary>Parts from a written brief, and Grasshopper inputs. The rules themselves are tested in motor/pruebas.</summary>
[Collection("geo")]
public class EncargoTests(Fixture f)
{
    const string Bloque = "Bloque mecanizado en aluminio para aceite, 30 L/min a 160 bar. Espacio 160 x 60 x 60 mm. Entrada G1/2 por la izquierda. 3 salidas G1/4 arriba cada 40 mm. 4 tornillos M6";

    (Evaluator, EvalContext, DesignGraph) Setup(string texto, params (string, object)[] mas)
    {
        f.Kernel.WorkDir = Path.Combine(Path.GetTempPath(), "everest-test-trabajo");
        var g = new DesignGraph { Settings = { ["voxel_mm"] = "0.3", ["material"] = "al6082" } };
        new AddNodeOp("ing.encargo", "e", Params: J.P([("texto", texto), .. mas])).Apply(g, f.Registry);
        return (new Evaluator(f.Registry), new EvalContext(g.Settings, f.Kernel), g);
    }

    [Fact]
    public void BriefBecomesOneExactSolid()
    {
        var (ev, ctx, g) = Setup(Bloque);
        var r = ev.Evaluate(g, ctx, 1).For("e")!;
        Assert.True(r.Status is NodeStatus.Computed or NodeStatus.Cached, r.Error);
        Assert.Equal(100, r.Metrics["exact_area_pct"], 3); // machined: nothing organic
        Assert.InRange(r.Metrics["mass_g"], 200, 160 * 60 * 60 * 2.7e-3);
        Assert.True(r.Metrics["min_wall_mm"] > 1);

        // the flow drives the part: more flow, more pressure drop or wider drills; never the same answer
        new SetParamsOp("e", J.P(("caudal_l_min", 60))).Apply(g, f.Registry);
        var r2 = ev.Evaluate(g, ctx, 2).For("e")!;
        Assert.True(r2.Status == NodeStatus.Computed, r2.Error);
        Assert.NotEqual(r.Metrics["mass_g"], r2.Metrics["mass_g"]);
    }

    [Fact]
    public void ImpossibleBriefSaysWhy()
    {
        var (ev, ctx, g) = Setup("Bloque mecanizado para agua, espacio 160 x 60 x 5 mm, 3 salidas arriba");
        var r = ev.Evaluate(g, ctx, 1).For("e")!;
        Assert.Contains("demasiado pequeño", r.Error);
    }

    [Fact]
    public void GrasshopperInputsKeepTheirType()
    {
        var o = GrasshopperNode.Entradas("Potencia [kW] = 800\nÁngulo = 12,5\nCon tapa = sí\nMaterial = Inconel 718\nn = p2\nA = B = 3", p => p == "p2" ? 7 : -1);
        var d = JsonDocument.Parse(o.ToJsonString()).RootElement;
        Assert.Equal(800, d.GetProperty("Potencia [kW]").GetDouble());
        Assert.Equal(12.5, d.GetProperty("Ángulo").GetDouble());
        Assert.True(d.GetProperty("Con tapa").GetBoolean());
        Assert.Equal("Inconel 718", d.GetProperty("Material").GetString());
        Assert.Equal(7, d.GetProperty("n").GetDouble());
        Assert.Equal(3, d.GetProperty("A = B").GetDouble());
        Assert.Throws<ArgumentException>(() => GrasshopperNode.Entradas("sin valor", _ => 0));
    }
}
