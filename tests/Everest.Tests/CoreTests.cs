using System.Text.Json;
using Everest.Core;
using Everest.Geometry;

namespace Everest.Tests;

public sealed class Fixture : IDisposable
{
    public NodeRegistry Registry { get; } = new();
    public GeometryKernel Kernel { get; } = new();
    public Fixture() => GeometryNodes.Register(Registry);
    public void Dispose() => Kernel.Dispose();
}

[CollectionDefinition("geo")] public class GeoCollection : ICollectionFixture<Fixture> { }

static class J
{
    public static Dictionary<string, JsonElement> P(params (string k, object v)[] items) =>
        items.ToDictionary(i => i.k, i => JsonSerializer.SerializeToElement(i.v));
}

public class UnitsTests
{
    [Theory]
    [InlineData("1.5 mm", 1.5)]
    [InlineData("2cm", 20)]
    [InlineData("0,5 in", 12.7)]
    [InlineData("3", 3)]
    [InlineData("1e-1 m", 100)]
    public void ParsesLengths(string text, double mm) => Assert.Equal(mm, Units.Parse(text, ParamKind.Length), 9);

    [Fact]
    public void RejectsUnknownUnit() => Assert.Throws<FormatException>(() => Units.Parse("3 parsecs", ParamKind.Length));
}

[Collection("geo")]
public class GraphTests(Fixture f)
{
    Project NewProject() => new(Path.Combine(Path.GetTempPath(), "everest-test-" + Guid.NewGuid()), f.Registry);

    [Fact]
    public void ConnectRejectsCycles()
    {
        var p = NewProject();
        p.Apply([new AddNodeOp("geo.box", "a"), new AddNodeOp("geo.offset", "o1"), new AddNodeOp("geo.offset", "o2"),
                 new ConnectOp("a", "o1", "in"), new ConnectOp("o1", "o2", "in")], "test");
        Assert.Throws<ArgumentException>(() => p.Apply([new ConnectOp("o2", "o1", "in")], "test"));
        Assert.Equal(2, p.Graph.Links.Count); // batch rejected, graph untouched
    }

    [Fact]
    public void BatchIsAtomic()
    {
        var p = NewProject();
        Assert.ThrowsAny<Exception>(() => p.Apply([new AddNodeOp("geo.box", "a"), new AddNodeOp("geo.nope", "b")], "test"));
        Assert.Empty(p.Graph.Nodes);
    }

    [Fact]
    public void UndoRedoRestoresParameters()
    {
        var p = NewProject();
        p.Apply([new AddNodeOp("geo.tube", "t", Params: J.P(("wall", "1 mm")))], "test");
        p.Apply([new SetParamsOp("t", J.P(("wall", "1.5 mm")))], "test");
        p.Undo("test");
        Assert.Equal(1.0, p.Graph.Get("t").Params["wall"]);
        p.Redo("test");
        Assert.Equal(1.5, p.Graph.Get("t").Params["wall"]);
    }

    [Fact]
    public void ProjectReloadsFromDisk()
    {
        var p = NewProject();
        p.Apply([new AddNodeOp("geo.sphere", "s", Params: J.P(("d", "12 mm")))], "test");
        var again = new Project(p.Folder, f.Registry);
        Assert.Equal(12, again.Graph.Get("s").Params["d"]);
    }
}

[Collection("geo")]
public class GeometryTests(Fixture f)
{
    EvalContext Ctx(DesignGraph g) => new(g.Settings, f.Kernel);

    [Fact]
    public void TubeVolumeMatchesAnalytic()
    {
        var g = new DesignGraph { Settings = { ["voxel_mm"] = "0.2" } };
        new AddNodeOp("geo.tube", "t", Params: J.P(("d", 20), ("wall", 1), ("h", 30))).Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        var r = ev.Evaluate(g, Ctx(g), 1).For("t")!;
        double analytic = Math.PI * (10 * 10 - 9 * 9) * 30;
        Assert.Equal(NodeStatus.Computed, r.Status);
        Assert.InRange(r.Metrics["volume_mm3"] / analytic, 0.98, 1.02);
    }

    [Fact]
    public void ShellLeavesWallInside()
    {
        var g = new DesignGraph { Settings = { ["voxel_mm"] = "0.25" } };
        new AddNodeOp("geo.box", "b", Params: J.P(("sx", 20), ("sy", 20), ("sz", 20))).Apply(g, f.Registry);
        new AddNodeOp("geo.shell", "s", Params: J.P(("t", 1))).Apply(g, f.Registry);
        new ConnectOp("b", "s", "in").Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        var r = ev.Evaluate(g, Ctx(g), 1).For("s")!;
        Assert.InRange(r.Metrics["volume_mm3"], 2168 * 0.95, 2168 * 1.05); // 20³ − 18³
    }

    /// <summary>Gate of camp 0: changing the wall of the tube recomputes only the tube and what depends on it.</summary>
    [Fact]
    public void ChangingOneParameterRecomputesOnlyDownstream()
    {
        var p = new Project(Path.Combine(Path.GetTempPath(), "everest-gate-" + Guid.NewGuid()), f.Registry);
        p.Apply([
            new AddNodeOp("geo.tube", "tubo", Params: J.P(("d", "20 mm"), ("wall", "1 mm"), ("h", "50 mm"))),
            new AddNodeOp("geo.cylinder", "brida", Params: J.P(("d", "40 mm"), ("h", "5 mm"))),
            new AddNodeOp("geo.union", "pieza"),
            new ConnectOp("tubo", "pieza", "a"), new ConnectOp("brida", "pieza", "b"),
        ], "sherpa");
        using var ev = new Evaluator(f.Registry);
        var first = ev.Evaluate(p.Graph, Ctx(p.Graph), p.Revision);
        Assert.Equal(3, first.Computed);

        p.Apply([new SetParamsOp("tubo", J.P(("wall", "1.5 mm")))], "user");
        var second = ev.Evaluate(p.Graph, Ctx(p.Graph), p.Revision);
        Assert.Equal(NodeStatus.Computed, second.For("tubo")!.Status);
        Assert.Equal(NodeStatus.Cached, second.For("brida")!.Status);
        Assert.Equal(NodeStatus.Computed, second.For("pieza")!.Status);
        Assert.True(second.For("tubo")!.Metrics["volume_mm3"] > first.For("tubo")!.Metrics["volume_mm3"]);

        p.Undo("user"); // back to 1 mm: everything comes from the cache
        var third = ev.Evaluate(p.Graph, Ctx(p.Graph), p.Revision);
        Assert.Equal(0, third.Computed);
    }

    [Fact]
    public void MissingInputIsReportedNotThrown()
    {
        var g = new DesignGraph();
        new AddNodeOp("geo.union", "u").Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        Assert.Equal(NodeStatus.Incomplete, ev.Evaluate(g, Ctx(g), 1).For("u")!.Status);
    }

    [Fact]
    public void MeshExportHasTriangles()
    {
        var g = new DesignGraph();
        new AddNodeOp("geo.sphere", "s").Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        var key = ev.Evaluate(g, Ctx(g), 1).For("s")!.Key;
        Assert.True(ev.TryGetOutputs(key, out var o));
        var bin = MeshExport.ToBinary((Solid)o.Values["out"]);
        Assert.True(BitConverter.ToUInt32(bin, 4) > 1000);
    }
}

[Collection("geo")]
public class ImportTests(Fixture f)
{
    [Fact]
    public void ImportedStlRoundTripsAndFileChangeInvalidates()
    {
        // Export a sphere to STL, import it back, then change the file and check the key changes
        var dir = Path.Combine(Path.GetTempPath(), "everest-imp-" + Guid.NewGuid()); Directory.CreateDirectory(dir);
        var g = new DesignGraph { Settings = { ["voxel_mm"] = "0.25" } };
        new AddNodeOp("geo.sphere", "s", Params: J.P(("d", 20))).Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        var ctx = new EvalContext(g.Settings, f.Kernel);
        var sk = ev.Evaluate(g, ctx, 1).For("s")!.Key;
        ev.TryGetOutputs(sk, out var so);
        var stl = Path.Combine(dir, "pieza.stl");
        MeshExport.SaveStl((Solid)so.Values["out"], stl);

        var g2 = new DesignGraph { Settings = { ["voxel_mm"] = "0.25" } };
        new AddNodeOp("geo.import_mesh", "imp", Params: J.P(("path", stl))).Apply(g2, f.Registry);
        var r1 = ev.Evaluate(g2, ctx, 1).For("imp")!;
        Assert.Equal(NodeStatus.Computed, r1.Status);
        Assert.InRange(r1.Metrics["volume_mm3"], 4189 * 0.97, 4189 * 1.03);
        Assert.Equal(NodeStatus.Cached, ev.Evaluate(g2, ctx, 2).For("imp")!.Status);

        File.AppendAllText(stl, " "); // any change to the file must invalidate the cache
        Assert.Equal(NodeStatus.Computed, ev.Evaluate(g2, ctx, 3).For("imp")!.Status);
    }

    [Fact]
    public void MissingFileIsAnErrorNotACrash()
    {
        var g = new DesignGraph();
        new AddNodeOp("geo.import_mesh", "imp", Params: J.P(("path", "C:/no/existe.stl"))).Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        Assert.Equal(NodeStatus.Error, ev.Evaluate(g, new EvalContext(g.Settings, f.Kernel), 1).For("imp")!.Status);
    }
}

[Collection("geo")]
public class VoxelSizeTests(Fixture f)
{
    /// <summary>Volume must be right at every voxel size (a bug made 0.1 mm read 19 % low).</summary>
    [Theory]
    [InlineData("0.5")]
    [InlineData("0.25")]
    [InlineData("0.1")]
    public void BoxVolumeIsRightAtAnyVoxelSize(string vox)
    {
        var g = new DesignGraph { Settings = { ["voxel_mm"] = vox } };
        new AddNodeOp("geo.box", "b", Params: J.P(("sx", 40), ("sy", 20), ("sz", 10))).Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        var r = ev.Evaluate(g, new EvalContext(g.Settings, f.Kernel), 1).For("b")!;
        Assert.InRange(r.Metrics["volume_mm3"], 8000 * 0.99, 8000 * 1.01);
    }
}

[Collection("geo")]
public class LargePartTests(Fixture f)
{
    /// <summary>Large parts use sampled slices for speed; the volume must stay accurate.</summary>
    [Fact]
    public void LargeCylinderVolumeWithSampledSlices()
    {
        var g = new DesignGraph { Settings = { ["voxel_mm"] = "0.25" } };
        new AddNodeOp("geo.cylinder", "c", Params: J.P(("d", 120), ("h", 120))).Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        var r = ev.Evaluate(g, new EvalContext(g.Settings, f.Kernel), 1).For("c")!;
        var analytic = Math.PI * 60 * 60 * 120;
        Assert.InRange(r.Metrics["volume_mm3"] / analytic, 0.995, 1.005);
    }

    [Fact]
    public void EvaluationCanBeCancelledBetweenNodes()
    {
        var g = new DesignGraph();
        new AddNodeOp("geo.sphere", "a").Apply(g, f.Registry);
        new AddNodeOp("geo.sphere", "b", Params: J.P(("x", 30))).Apply(g, f.Registry);
        using var ev = new Evaluator(f.Registry);
        using var cts = new CancellationTokenSource();
        var seen = new List<string>();
        Assert.Throws<OperationCanceledException>(() =>
            ev.Evaluate(g, new EvalContext(g.Settings, f.Kernel), 1, (i, n, node) => { seen.Add(node); cts.Cancel(); }, cts.Token));
        Assert.Single(seen);
    }
}


[Collection("geo")]
public class ProcessAndMessageTests(Fixture f)
{
    [Fact]
    public void OldProcessMapIsMigratedKeepingGeometryResult()
    {
        var dir = Path.Combine(Path.GetTempPath(), "everest-mig-" + Guid.NewGuid()); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "process.json"),
            """{"steps":[{"id":"requisitos","name":"Requisitos","status":"ok","note":"r"},{"id":"diseno","name":"Diseño","status":"ok","note":"puerta"}]}""");
        var p = new Project(dir, f.Registry);
        Assert.Equal(ProcessMap.CurrentVersion, p.Process.Version);
        Assert.Equal(StepStatus.Ok, p.Process.Steps.First(s => s.Id == "requisitos").Status);
        Assert.Equal(StepStatus.Ok, p.Process.Steps.First(s => s.Id == "geometria").Status);
        Assert.Equal(StepStatus.InProgress, p.Process.Steps.First(s => s.Id == "diseno").Status);
        Assert.All(p.Process.Steps.Where(s => s.Parent == "diseno"), s => Assert.True(s.HasGraph));
    }

    [Fact]
    public void MessagesAreLoggedWithoutUndoAndSurviveReload()
    {
        var p = new Project(Path.Combine(Path.GetTempPath(), "everest-msg-" + Guid.NewGuid()), f.Registry);
        p.Apply([new MessageOp("Hola Sherpa")], "user");
        Assert.False(p.CanUndo);
        var again = new Project(p.Folder, f.Registry);
        Assert.Contains(again.Log, e => e.Kind == "message" && e.Summary == "Hola Sherpa" && e.Actor == "user");
    }

    [Fact]
    public void NodesGetAGroupAndCanBeRegrouped()
    {
        var p = new Project(Path.Combine(Path.GetTempPath(), "everest-grp-" + Guid.NewGuid()), f.Registry);
        p.Apply([new AddNodeOp("geo.box", "b")], "user");
        Assert.Equal("geometria", p.Graph.Get("b").Group);
        p.Apply([new SetGroupOp("proceso", ["b"])], "user");
        Assert.Equal("proceso", p.Graph.Get("b").Group);
        Assert.Throws<ArgumentException>(() => p.Apply([new SetGroupOp("nada", ["b"])], "user"));
    }
}

[Collection("geo")]
public class FrameTests(Fixture f)
{
    [Fact]
    public void FramesGroupNodesWithoutChangingResults()
    {
        var p = new Project(Path.Combine(Path.GetTempPath(), "everest-frm-" + Guid.NewGuid()), f.Registry);
        p.Apply([new AddNodeOp("geo.box", "a"), new AddNodeOp("geo.sphere", "b"), new AddNodeOp("geo.union", "u"),
                 new ConnectOp("a", "u", "a"), new ConnectOp("b", "u", "b")], "user");
        using var ev = new Evaluator(f.Registry);
        var before = ev.Evaluate(p.Graph, new EvalContext(p.Graph.Settings, f.Kernel), 1).For("u")!.Key;
        p.Apply([new AddFrameOp("Entradas", ["a", "b"], "entradas")], "user");
        p.Apply([new UpdateFrameOp("entradas", Collapsed: true)], "user");
        Assert.True(p.Graph.Frames.Single().Collapsed);
        Assert.Equal(before, ev.Evaluate(p.Graph, new EvalContext(p.Graph.Settings, f.Kernel), 2).For("u")!.Key);
        p.Apply([new AddFrameOp("Solo b", ["b"])], "user"); // a node lives in one block only
        Assert.Equal(["a"], p.Graph.Frames.First(x => x.Id == "entradas").Nodes);
        p.Apply([new RemoveNodeOp("a")], "user"); // an empty block disappears
        Assert.DoesNotContain(p.Graph.Frames, x => x.Id == "entradas");
    }
}

[Collection("geo")]
public class NewNodesTests(Fixture f)
{
    (Evaluator ev, EvalContext ctx, DesignGraph g) Setup(string vox = "0.25")
    {
        var g = new DesignGraph { Settings = { ["voxel_mm"] = vox } };
        return (new Evaluator(f.Registry), new EvalContext(g.Settings, f.Kernel), g);
    }
    static void Add(DesignGraph g, NodeRegistry r, params GraphOp[] ops) { foreach (var o in ops) o.Apply(g, r); }

    [Fact]
    public void TransformMovesAndRotates()
    {
        var (ev, ctx, g) = Setup();
        Add(g, f.Registry, new AddNodeOp("geo.box", "b", Params: J.P(("sx", 40), ("sy", 10), ("sz", 10))),
            new AddNodeOp("geo.transform", "t", Params: J.P(("dx", "100 mm"), ("rz", "90 deg"))), new ConnectOp("b", "t", "in"));
        var r = ev.Evaluate(g, ctx, 1).For("t")!;
        Assert.Equal(NodeStatus.Computed, r.Status);
        Assert.InRange(r.Metrics["size_x_mm"], 9.5, 10.5);  // rotated: 40 along Y now
        Assert.InRange(r.Metrics["size_y_mm"], 39.5, 40.5);
        Assert.InRange(r.Metrics["volume_mm3"], 4000 * 0.98, 4000 * 1.02);
    }

    [Fact]
    public void PatternsMultiplyVolume()
    {
        var (ev, ctx, g) = Setup();
        Add(g, f.Registry, new AddNodeOp("geo.cylinder", "c", Params: J.P(("d", 6), ("h", 5), ("x", 20))),
            new AddNodeOp("geo.pattern_polar", "p", Params: J.P(("count", 6))), new ConnectOp("c", "p", "in"),
            new AddNodeOp("geo.pattern_linear", "l", Params: J.P(("count", 3), ("dx", 10))), new ConnectOp("c", "l", "in"));
        var rep = ev.Evaluate(g, ctx, 1);
        double one = rep.For("c")!.Metrics["volume_mm3"];
        Assert.InRange(rep.For("p")!.Metrics["volume_mm3"] / one, 5.85, 6.15);
        Assert.InRange(rep.For("l")!.Metrics["volume_mm3"] / one, 2.92, 3.08);
    }

    [Fact]
    public void MirrorKeepsOriginal()
    {
        var (ev, ctx, g) = Setup();
        Add(g, f.Registry, new AddNodeOp("geo.box", "b", Params: J.P(("sx", 10), ("sy", 10), ("sz", 10), ("x", 20))),
            new AddNodeOp("geo.mirror", "m"), new ConnectOp("b", "m", "in"));
        var r = ev.Evaluate(g, ctx, 1).For("m")!;
        Assert.InRange(r.Metrics["size_x_mm"], 49.5, 50.5);
        Assert.InRange(r.Metrics["volume_mm3"], 2000 * 0.98, 2000 * 1.02);
    }

    [Fact]
    public void GyroidFillsAboutTheExpectedFraction()
    {
        // A gyroid sheet of thickness t and cell L fills ≈ t·A/V, with A/V ≈ 3.1/L for the gyroid
        var (ev, ctx, g) = Setup();
        Add(g, f.Registry, new AddNodeOp("geo.box", "b", Params: J.P(("sx", 24), ("sy", 24), ("sz", 24))),
            new AddNodeOp("geo.tpms", "t", Params: J.P(("cell", 8), ("t0", 1), ("t1", 1))), new ConnectOp("b", "t", "in"));
        var rep = ev.Evaluate(g, ctx, 1);
        double frac = rep.For("t")!.Metrics["volume_mm3"] / rep.For("b")!.Metrics["volume_mm3"];
        Assert.InRange(frac, 0.30, 0.47); // 3.1·1/8 ≈ 0.39
    }

    [Fact]
    public void StrutLatticeAndInfillProduceLighterParts()
    {
        var (ev, ctx, g) = Setup("0.3");
        Add(g, f.Registry, new AddNodeOp("geo.box", "b", Params: J.P(("sx", 24), ("sy", 24), ("sz", 24))),
            new AddNodeOp("geo.strut_lattice", "s", Params: J.P(("type", "octet"))), new ConnectOp("b", "s", "in"),
            new AddNodeOp("geo.infill", "i"), new ConnectOp("b", "i", "in"));
        var rep = ev.Evaluate(g, ctx, 1);
        double box = rep.For("b")!.Metrics["volume_mm3"];
        Assert.Equal(NodeStatus.Computed, rep.For("s")!.Status);
        Assert.InRange(rep.For("s")!.Metrics["volume_mm3"] / box, 0.02, 0.5);
        Assert.InRange(rep.For("i")!.Metrics["volume_mm3"] / box, 0.2, 0.8);
        Assert.Throws<ArgumentException>(() => new SetParamsOp("s", J.P(("type", "nope"))).Apply(g, f.Registry));
    }

    [Fact]
    public void OverhangOfSphereMatchesTheSphericalCap()
    {
        // Area of a sphere facing down within 45° of −Z: 2πR²(1 − cos45°)
        var (ev, ctx, g) = Setup("0.2");
        Add(g, f.Registry, new AddNodeOp("geo.sphere", "s", Params: J.P(("d", 20), ("z", 10))),
            new AddNodeOp("ana.overhang", "o"), new ConnectOp("s", "o", "in"),
            new AddNodeOp("geo.box", "b"), new AddNodeOp("ana.overhang", "ob"), new ConnectOp("b", "ob", "in"));
        var rep = ev.Evaluate(g, ctx, 1);
        // minus the band resting on the plate (1.5 voxels high), which never needs support
        double cap = 2 * Math.PI * 100 * (1 - Math.Cos(Math.PI / 4)) - 2 * Math.PI * 10 * 0.3;
        Assert.InRange(rep.For("o")!.Metrics["overhang_area_mm2"], cap * 0.95, cap * 1.05);
        Assert.InRange(rep.For("ob")!.Metrics["overhang_area_mm2"], 0, 1); // a box resting on the plate needs no support
    }

    [Fact]
    public void ThinWallsFindsAThinPlateButNotSharpEdges()
    {
        var (ev, ctx, g) = Setup("0.1");
        Add(g, f.Registry, new AddNodeOp("geo.box", "thick", Params: J.P(("sx", 10), ("sy", 10), ("sz", 10))),
            new AddNodeOp("ana.thin_walls", "a1", Params: J.P(("tmin", 0.8))), new ConnectOp("thick", "a1", "in"),
            new AddNodeOp("geo.box", "plate", Params: J.P(("sx", 10), ("sy", 0.5), ("sz", 10), ("x", 30))),
            new AddNodeOp("ana.thin_walls", "a2", Params: J.P(("tmin", 0.8))), new ConnectOp("plate", "a2", "in"));
        var rep = ev.Evaluate(g, ctx, 1);
        Assert.InRange(rep.For("a1")!.Metrics["thin_pct"], 0, 0.1); // a solid block: only resampling noise
        Assert.InRange(rep.For("a2")!.Metrics["thin_pct"], 80, 101);
    }

    [Fact]
    public void RequirementsUseMaterialMassWithoutRecomputingGeometry()
    {
        var p = new Project(Path.Combine(Path.GetTempPath(), "everest-req-" + Guid.NewGuid()), f.Registry);
        p.Apply([new AddNodeOp("geo.box", "b", Params: J.P(("sx", 10), ("sy", 10), ("sz", 10))),
                 new SetSettingOp("material", "ti64"),
                 new AddRequirementOp("Masa máxima", "b", "mass_g", "<=", 5),
                 new AddRequirementOp("Altura mínima", "b", "size_z_mm", ">=", 20)], "user");
        var ev = new Evaluator(f.Registry);
        var rep = ev.Evaluate(p.Graph, new EvalContext(p.Graph.Settings, f.Kernel), 1);
        var res = RequirementEngine.Check(p.Graph, rep);
        Assert.True(res[0].Pass);                    // 1 cm³ of Ti-6Al-4V = 4.43 g
        Assert.InRange(res[0].Actual!.Value, 4.38, 4.48);
        Assert.False(res[1].Pass);
        p.Apply([new SetSettingOp("material", "in718")], "user");
        var rep2 = ev.Evaluate(p.Graph, new EvalContext(p.Graph.Settings, f.Kernel), 2);
        Assert.Equal(0, rep2.Computed);              // material never recomputes geometry
        Assert.False(RequirementEngine.Check(p.Graph, rep2)[0].Pass); // 8.19 g > 5 g
    }
}

public class RequirementJsonTests
{
    [Fact]
    public void AddRequirementParsesFromJson()
    {
        var ops = System.Text.Json.JsonSerializer.Deserialize<List<GraphOp>>(
            """[{"op":"add_requirement","name":"m","node":"b","metric":"mass_g","criterion":">=","value":2.5}]""", DesignGraph.Json)!;
        var a = Assert.IsType<AddRequirementOp>(ops[0]);
        Assert.Equal(">=", a.Criterion);
        Assert.Equal(2.5, a.Value);
    }
}

[Collection("geo")]
public class SurfaceAndGridTests(Fixture f)
{
    (Evaluator ev, EvalContext ctx, DesignGraph g) Setup(string vox = "0.25")
    {
        var g = new DesignGraph { Settings = { ["voxel_mm"] = vox } };
        return (new Evaluator(f.Registry), new EvalContext(g.Settings, f.Kernel), g);
    }
    void Add(DesignGraph g, params GraphOp[] ops) { foreach (var o in ops) o.Apply(g, f.Registry); }
    static AddNodeOp Node(string type, string id, string? texts = null, params (string, object)[] p)
    {
        var ps = J.P(p);
        if (texts is not null) foreach (var kv in texts.Split('|')) { var x = kv.Split('=', 2); ps[x[0]] = System.Text.Json.JsonSerializer.SerializeToElement(x[1]); }
        return new AddNodeOp(type, id, Params: ps);
    }

    static string WriteAsciiBox(string dir, float s)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "caja-ascii.stl");
        var v = new System.Numerics.Vector3[8];
        for (int k = 0; k < 8; k++) v[k] = new((k & 1) * s, ((k >> 1) & 1) * s, ((k >> 2) & 1) * s);
        int[][] q = [[0, 2, 3, 1], [4, 5, 7, 6], [0, 1, 5, 4], [1, 3, 7, 5], [3, 2, 6, 7], [2, 0, 4, 6]];
        var sb = new System.Text.StringBuilder("solid caja\n");
        void T(int a, int b, int c) => sb.Append(System.FormattableString.Invariant($"facet normal 0 0 0\nouter loop\nvertex {v[a].X} {v[a].Y} {v[a].Z}\nvertex {v[b].X} {v[b].Y} {v[b].Z}\nvertex {v[c].X} {v[c].Y} {v[c].Z}\nendloop\nendfacet\n"));
        foreach (var f in q) { T(f[0], f[1], f[2]); T(f[0], f[2], f[3]); }
        sb.Append("endsolid caja\n");
        File.WriteAllText(path, sb.ToString());
        // faces sidecar: 6 B-rep faces, 2 triangles each
        File.WriteAllText(path + ".faces.json", "{\"ranges\":[[0,1],[2,3],[4,5],[6,7],[8,9],[10,11]]}");
        return path;
    }

    [Fact]
    public void ImportsAsciiStlWithStepFacesAndPicksAWholeFace()
    {
        var (ev, ctx, g) = Setup();
        var path = WriteAsciiBox(Path.Combine(Path.GetTempPath(), "everest-imp-" + Guid.NewGuid()), 20);
        Add(g, Node("geo.import_mesh", "i", $"path={path}"),
            Node("sel.surface", "s", "seeds=10, 10, 20"), new ConnectOp("i", "s", "in"));
        var rep = ev.Evaluate(g, ctx, 1);
        Assert.Equal(NodeStatus.Computed, rep.For("i")!.Status);
        Assert.InRange(rep.For("i")!.Metrics["volume_mm3"], 7900, 8100);
        Assert.Equal(6, rep.For("i")!.Metrics["brep_faces"]);
        Assert.Equal(400, rep.For("s")!.Metrics["selected_area_mm2"], 1); // the exact top face
        Assert.Equal(1, rep.For("s")!.Metrics["selected_faces"]);
    }

    [Fact]
    public void ThreeMfRoundTrip()
    {
        var (ev, ctx, g) = Setup();
        Add(g, Node("geo.box", "b", null, ("sx", 10), ("sy", 20), ("sz", 30)));
        var rep = ev.Evaluate(g, ctx, 1);
        Assert.True(ev.TryGetOutputs(rep.For("b")!.Key, out var o));
        var path = Path.Combine(Path.GetTempPath(), $"everest-{Guid.NewGuid()}.3mf");
        MeshExport.Save3mf((Solid)o.Values["out"], path, "b", "Ti-6Al-4V");
        Add(g, Node("geo.import_mesh", "i", $"path={path}"));
        var r = ev.Evaluate(g, ctx, 2).For("i")!;
        Assert.Equal(NodeStatus.Computed, r.Status);
        Assert.InRange(r.Metrics["volume_mm3"], 6000 * 0.98, 6000 * 1.02);
    }

    [Fact]
    public void SelectsGrowsThickensAndCuts()
    {
        var (ev, ctx, g) = Setup();
        Add(g, Node("geo.box", "b", null, ("sx", 20), ("sy", 20), ("sz", 20)),
            Node("sel.surface", "top", "seeds=0, 0, 20"), new ConnectOp("b", "top", "in"),
            Node("sel.surface", "up", "mode=direccion"), new ConnectOp("b", "up", "in"),
            Node("sel.thicken", "t", null, ("t", 2)), new ConnectOp("top", "t", "surf", "surf"),
            Node("geo.box", "slab", null, ("sx", 40), ("sy", 40), ("sz", 10)),
            Node("sel.surface", "slabtop", "seeds=0, 0, 10"), new ConnectOp("slab", "slabtop", "in"),
            Node("sel.cut", "c"), new ConnectOp("b", "c", "in"), new ConnectOp("slabtop", "c", "surf", "surf"));
        var rep = ev.Evaluate(g, ctx, 1);
        foreach (var id in new[] { "top", "up", "t", "c" }) Assert.True(rep.For(id)!.Status == NodeStatus.Computed, $"{id}: {rep.For(id)!.Error}");
        Assert.InRange(rep.For("top")!.Metrics["selected_area_mm2"], 400 * 0.9, 400 * 1.1);
        Assert.InRange(rep.For("up")!.Metrics["selected_area_mm2"], 400 * 0.85, 400 * 1.1);
        Assert.InRange(rep.For("t")!.Metrics["volume_mm3"], 800 * 0.85, 800 * 1.15);
        Assert.InRange(rep.For("c")!.Metrics["volume_mm3"], 4000 * 0.97, 4000 * 1.03); // lower half of the box
    }

    [Fact]
    public void OrthogridPocketsRemoveTheExpectedMaterial()
    {
        var (ev, ctx, g) = Setup("0.3");
        Add(g, Node("geo.box", "p", null, ("sx", 100), ("sy", 100), ("sz", 5)),
            Node("sel.surface", "top", "seeds=1, 1, 5"), new ConnectOp("p", "top", "in"),
            Node("lat.isogrid", "iso", "pattern=orthogrid|axis=z", ("cell", 20), ("w", 2), ("h", 3), ("frame", 2), ("node_r", 0)),
            new ConnectOp("p", "iso", "in"), new ConnectOp("top", "iso", "surf", "surf"));
        var r = ev.Evaluate(g, ctx, 1).For("iso")!;
        Assert.True(r.Status == NodeStatus.Computed, r.Error);
        // pockets: 81 % of the area inside the 2 mm frame, 3 mm deep
        double expected = 96 * 96 * 0.81 * 3;
        Assert.InRange(r.Metrics["mass_saving_mm3"], expected * 0.88, expected * 1.12);
    }

    [Fact]
    public void IsogridWrapsACylinderAndConformalLatticeLightens()
    {
        var (ev, ctx, g) = Setup("0.4");
        Add(g, Node("geo.cylinder", "c", null, ("d", 60), ("h", 40)),
            Node("sel.surface", "side", "mode=direccion", ("dx", 1), ("dy", 0), ("dz", 0), ("cone", 180)),
            new ConnectOp("c", "side", "in"),
            Node("lat.isogrid", "iso", "mode=anadir|mapping=cilindrica|axis=z", ("cell", 25), ("w", 2), ("h", 2), ("frame", 0)),
            new ConnectOp("c", "iso", "in"), new ConnectOp("side", "iso", "surf", "surf"),
            Node("lat.conformal", "conf", "mapping=cilindrica|axis=z", ("depth", 6), ("cell", 8), ("cell_w", 6)),
            new ConnectOp("c", "conf", "in"), new ConnectOp("side", "conf", "surf", "surf"));
        var rep = ev.Evaluate(g, ctx, 1);
        var iso = rep.For("iso")!; var conf = rep.For("conf")!;
        Assert.True(iso.Status == NodeStatus.Computed, iso.Error);
        Assert.True(conf.Status == NodeStatus.Computed, conf.Error);
        double circ = Math.PI * 60;
        Assert.InRange(Math.Abs(Math.IEEERemainder(circ / iso.Metrics["cell_eff_mm"], 1)), 0, 0.02); // closes on itself (cell rounded to µm)
        Assert.True(iso.Metrics["mass_saving_mm3"] < 0);                              // ribs were added
        Assert.InRange(conf.Metrics["mass_saving_mm3"], 1000, 40000);
    }

    [Fact]
    public void ManifoldRoutesAroundAKeepOut()
    {
        var (ev, ctx, g) = Setup("0.4");
        Add(g, Node("geo.box", "space", null, ("sx", 100), ("sy", 50), ("sz", 50)),
            Node("geo.cylinder", "post", null, ("d", 16), ("h", 50)),
            Node("fl.manifold", "m", "inlet=-50, 0, 25|outlets=50, 15, 25; 50, -15, 25", ("d", 6), ("wall", 1.5)),
            new ConnectOp("space", "m", "space"), new ConnectOp("post", "m", "keepout"),
            new AddNodeOp("geo.intersect", "clash"), new ConnectOp("m", "clash", "a", "fluid"), new ConnectOp("post", "clash", "b"));
        var rep = ev.Evaluate(g, ctx, 1);
        var m = rep.For("m")!;
        Assert.True(m.Status == NodeStatus.Computed, m.Error);
        Assert.Equal(2, m.Metrics["outlets"]);
        Assert.InRange(m.Metrics["longest_route_mm"], 100, 220);
        // the channels go round the post: their intersection is empty
        Assert.NotEqual(NodeStatus.Computed, rep.For("clash")!.Status);
    }

    [Fact]
    public void TeardropSectionHasItsAnalyticArea()
    {
        // horizontal straight channel, r = 3: teardrop area = (π + 0.215) r², round = π r²; length 60 + 2 × 2.5 opening + round end caps
        var (ev, ctx, g) = Setup("0.2");
        Add(g, Node("fl.manifold", "gota", "inlet=0, 0, 10|outlets=60, 0, 10|section=gota", ("d", 6), ("wall", 1.5)),
            Node("fl.manifold", "redonda", "inlet=0, 0, 10|outlets=60, 0, 10|section=redonda", ("d", 6), ("wall", 1.5)));
        var rep = ev.Evaluate(g, ctx, 1);
        Assert.True(rep.For("gota")!.Status == NodeStatus.Computed, rep.For("gota")!.Error);
        Assert.True(rep.For("redonda")!.Status == NodeStatus.Computed, rep.For("redonda")!.Error);
        double caps = 4.0 / 3 * Math.PI * 27;
        double tear = (Math.PI + 0.215) * 9 * 65 + caps, round = Math.PI * 9 * 65 + caps;
        Assert.InRange(rep.For("gota")!.Metrics["fluid_volume_mm3"], tear * 0.96, tear * 1.04);
        Assert.InRange(rep.For("redonda")!.Metrics["fluid_volume_mm3"], round * 0.96, round * 1.04);
        Assert.Equal(100, rep.For("gota")!.Metrics["below_angle_pct"]);
    }
}
