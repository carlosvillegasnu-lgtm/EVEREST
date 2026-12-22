using System.Numerics;
using Everest.Core;
using Everest.Geometry;
using Xunit;

namespace Everest.Tests;

/// <summary>Exact B-rep and FEA through the Python engine, against exact volumes and beam theory.</summary>
[Collection("geo")]
public class BrepSimTests(Fixture f)
{
    (Evaluator ev, EvalContext ctx, DesignGraph g) Setup(string vox = "0.5")
    {
        f.Kernel.WorkDir = Path.Combine(Path.GetTempPath(), "everest-test-trabajo");
        var g = new DesignGraph { Settings = { ["voxel_mm"] = vox, ["material"] = "ti64" } };
        return (new Evaluator(f.Registry), new EvalContext(g.Settings, f.Kernel), g);
    }
    void Add(DesignGraph g, params GraphOp[] ops) { foreach (var o in ops) o.Apply(g, f.Registry); }
    static AddNodeOp Node(string type, string id, string? texts = null, params (string, object)[] p)
    {
        var ps = J.P(p);
        if (texts is not null) foreach (var kv in texts.Split('|')) { var x = kv.Split('=', 2); ps[x[0]] = System.Text.Json.JsonSerializer.SerializeToElement(x[1]); }
        return new AddNodeOp(type, id, Params: ps);
    }
    static void Ok(EvalReport rep, params string[] ids)
    {
        foreach (var id in ids) Assert.True(rep.For(id)!.Status is NodeStatus.Computed or NodeStatus.Cached, $"{id}: {rep.For(id)!.Error}");
    }

    [Fact]
    public void StepStaysExactAndTakesAMachiningAllowanceOnAPickedFace()
    {
        var (ev, ctx, g) = Setup();
        var step = Path.Combine(AppContext.BaseDirectory, "brida.step");
        Add(g, Node("brep.import_step", "s", $"path={step}"),
            Node("sel.surface", "top", "seeds=30, 0, 6"), new ConnectOp("s", "top", "in"),
            Node("brep.allowance", "a", null, ("t", 1)), new ConnectOp("s", "a", "in"), new ConnectOp("top", "a", "surf", "surf"),
            Node("brep.cylinder", "c", null, ("d", 10), ("h", 100), ("x", 30)),
            Node("brep.subtract", "cut"), new ConnectOp("a", "cut", "a"), new ConnectOp("c", "cut", "b"));
        var rep = ev.Evaluate(g, ctx, 1);
        Ok(rep, "s", "top", "a", "cut");
        Assert.Equal(48720.9, rep.For("s")!.Metrics["volume_mm3"], 0);              // build123d's exact volume
        Assert.Equal(13, rep.For("s")!.Metrics["brep_faces"]);
        Assert.Equal(1, rep.For("top")!.Metrics["selected_faces"]);
        Assert.InRange(rep.For("top")!.Metrics["selected_area_mm2"], 3890, 3894);   // 80×60 − π15² − 4π2² exactly 3892
        Assert.InRange(rep.For("a")!.Metrics["volume_mm3"], 48720.9 + 3892 - 1, 48720.9 + 3892 + 1);
        Assert.Equal(1, rep.For("a")!.Metrics["valid"]);
        // exact hole through the raised flange (7 mm thick there): π·5²·7
        Assert.InRange(rep.For("a")!.Metrics["volume_mm3"] - rep.For("cut")!.Metrics["volume_mm3"], Math.PI * 25 * 7 - 0.5, Math.PI * 25 * 7 + 0.5);
    }

    [Fact]
    public void CantileverMatchesBeamTheory()
    {
        // 100 × 10 × 10 mm Ti-6Al-4V, root fixed, 100 N down at the tip: δ = FL³/3EI, f1 = (1.875²/2π)·√(EI/ρAL⁴)
        var (ev, ctx, g) = Setup();
        Add(g, Node("brep.box", "beam", null, ("sx", 100), ("sy", 10), ("sz", 10)),
            Node("sel.surface", "root", "seeds=-50, 0, 5"), new ConnectOp("beam", "root", "in"),
            Node("sel.surface", "tip", "seeds=50, 0, 5"), new ConnectOp("beam", "tip", "in"),
            Node("sim.static", "st", null, ("fz", -100), ("h", 3)),
            new ConnectOp("beam", "st", "part"), new ConnectOp("root", "st", "fixed", "surf"), new ConnectOp("tip", "st", "load", "surf"),
            Node("sim.modal", "mo", null, ("modes", 3), ("h", 3)),
            new ConnectOp("beam", "mo", "part"), new ConnectOp("root", "mo", "fixed", "surf"),
            // the same beam as voxels: hexahedral mesh
            Node("geo.box", "vbeam", null, ("sx", 100), ("sy", 10), ("sz", 10)),
            Node("sel.surface", "vroot", "seeds=-50, 0, 5"), new ConnectOp("vbeam", "vroot", "in"),
            Node("sel.surface", "vtip", "seeds=50, 0, 5"), new ConnectOp("vbeam", "vtip", "in"),
            Node("sim.static", "vst", null, ("fz", -100), ("h", 1)),
            new ConnectOp("vbeam", "vst", "part"), new ConnectOp("vroot", "vst", "fixed", "surf"), new ConnectOp("vtip", "vst", "load", "surf"));
        var rep = ev.Evaluate(g, ctx, 1);
        Ok(rep, "st", "mo", "vst");
        double E = 113_800, I = 1e4 / 12, rho = 4.43e-9;
        double delta = 100 * 1e6 / (3 * E * I);
        double f1 = 1.875104 * 1.875104 / (2 * Math.PI) * Math.Sqrt(E * I / (rho * 100 * 1e8));
        Assert.InRange(rep.For("st")!.Metrics["max_displacement_mm"], delta * 0.98, delta * 1.02);
        Assert.InRange(rep.For("st")!.Metrics["loaded_area_mm2"], 99.9, 100.1);
        Assert.InRange(rep.For("mo")!.Metrics["freq_1_hz"], f1 * 0.98, f1 * 1.02);
        Assert.InRange(rep.For("vst")!.Metrics["max_displacement_mm"], delta * 0.9, delta * 1.06);
        Assert.InRange(rep.For("st")!.Metrics["safety_factor"], 880 / 90.0, 880 / 50.0); // σ ≈ 60 MPa at the root
    }

    [Fact]
    public void ResultsRoundTripThroughVtuAndDriveSampling()
    {
        var (ev, ctx, g) = Setup();
        Add(g, Node("brep.box", "beam", null, ("sx", 100), ("sy", 10), ("sz", 10)),
            Node("sel.surface", "root", "seeds=-50, 0, 5"), new ConnectOp("beam", "root", "in"),
            Node("sel.surface", "tip", "seeds=50, 0, 5"), new ConnectOp("beam", "tip", "in"),
            Node("sim.static", "st", null, ("fz", -100), ("h", 4)),
            new ConnectOp("beam", "st", "part"), new ConnectOp("root", "st", "fixed", "surf"), new ConnectOp("tip", "st", "load", "surf"));
        var rep = ev.Evaluate(g, ctx, 1);
        Ok(rep, "st");
        Assert.True(ev.TryGetOutputs(rep.For("st")!.Key, out var o));
        var field = (SimField)o.Values["field"];
        // bending stress is high at the root, near zero at the tip
        Assert.True(field.Sample("von_mises", new Vector3(-45, 0, 10)) > 4 * field.Sample("von_mises", new Vector3(45, 0, 10)));
        Add(g, Node("sim.import_results", "imp", $"path={field.VtuPath}"));
        var r2 = ev.Evaluate(g, ctx, 2).For("imp")!;
        Assert.True(r2.Status == NodeStatus.Computed, r2.Error);
        Assert.True(ev.TryGetOutputs(r2.Key, out var o2));
        var back = (SimField)o2.Values["field"];
        Assert.Contains("von_mises", back.Names);
        Assert.Contains("u_magnitud", back.Names);
        Assert.Equal(field.Points.Length, back.Points.Length);
    }
}

[Collection("geo")]
public class GradedAndFieldTests(Fixture f)
{
    [Fact]
    public void FieldLookupIsExactAndFastFarFromThePoints()
    {
        // a results file with random points; queries near and very far (the case that used to hang)
        var rng = new Random(1);
        var pts = Enumerable.Range(0, 20000).Select(_ => new Vector3((float)rng.NextDouble() * 100, (float)rng.NextDouble() * 50, (float)rng.NextDouble() * 20)).ToArray();
        var path = Path.Combine(Path.GetTempPath(), $"everest-{Guid.NewGuid()}.evf");
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write("EVF1"u8.ToArray()); w.Write((uint)pts.Length); w.Write(0u); w.Write(1u);
            foreach (var p in pts) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
            var name = "x"u8.ToArray(); w.Write((ushort)name.Length); w.Write(name); w.Write((byte)1);
            foreach (var p in pts) w.Write(p.X);
        }
        var field = new SimField(path);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int k = 0; k < 20000; k++)
        {
            var q = new Vector3((float)rng.NextDouble() * 400 - 150, (float)rng.NextDouble() * 400 - 150, (float)rng.NextDouble() * 400 - 150);
            float got = field.Sample("x", q);
            if (k % 500 == 0)
            {
                var exact = pts.MinBy(p => Vector3.DistanceSquared(p, q));
                Assert.Equal(exact.X, got, 4);
            }
        }
        Assert.True(sw.ElapsedMilliseconds < 3000, $"20 000 consultas en {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void GradedLatticeBlendsTypesAndFollowsThickness()
    {
        var g = new DesignGraph { Settings = { ["voxel_mm"] = "0.3" } };
        var ev = new Evaluator(f.Registry); var ctx = new EvalContext(g.Settings, f.Kernel);
        System.Text.Json.JsonElement T(string v) => System.Text.Json.JsonSerializer.SerializeToElement(v);
        new AddNodeOp("geo.box", "c", Params: J.P(("sx", 30), ("sy", 30), ("sz", 30))).Apply(g, f.Registry);
        var thin = J.P(("cell", 8), ("t0", 0.5), ("t1", 0.5)); thin["thick"] = T("fijo"); thin["blend"] = T("fijo");
        var thick = J.P(("cell", 8), ("t0", 1.2), ("t1", 1.2)); thick["thick"] = T("fijo"); thick["blend"] = T("fijo");
        var graded = J.P(("cell", 8), ("t0", 0.5), ("t1", 1.2), ("thick_a", 0), ("thick_b", 30)); graded["thick"] = T("z");
        graded["type_a"] = T("gyroid"); graded["type_b"] = T("schwarz_p"); graded["blend"] = T("z"); graded["blend_a"] = T("5"); graded["blend_b"] = T("25");
        foreach (var (id, p) in new[] { ("thin", thin), ("thick", thick), ("graded", graded) })
        {
            new AddNodeOp("lat.graded", id, Params: p).Apply(g, f.Registry);
            new ConnectOp("c", id, "in").Apply(g, f.Registry);
        }
        var rep = ev.Evaluate(g, ctx, 1);
        double vThin = rep.For("thin")!.Metrics["volume_mm3"], vThick = rep.For("thick")!.Metrics["volume_mm3"], vG = rep.For("graded")!.Metrics["volume_mm3"];
        Assert.True(vThick > 2 * vThin);
        Assert.InRange(vG, vThin * 1.1, vThick * 0.95); // in between: thickness grows with height
        // "according to a field" without a field connected is a clear error, not a hang
        var bad = J.P(("cell", 8)); bad["thick"] = T("campo");
        new AddNodeOp("lat.graded", "bad", Params: bad).Apply(g, f.Registry);
        new ConnectOp("c", "bad", "in").Apply(g, f.Registry);
        var r = ev.Evaluate(g, ctx, 2).For("bad")!;
        Assert.Equal(NodeStatus.Error, r.Status);
        Assert.Contains("conecta", r.Error);
    }

    [Fact]
    public void CancellingStopsALongNodeQuickly()
    {
        var g = new DesignGraph { Settings = { ["voxel_mm"] = "0.1" } }; // fine voxels: a long lattice
        var ev = new Evaluator(f.Registry); var ctx = new EvalContext(g.Settings, f.Kernel);
        new AddNodeOp("geo.box", "c", Params: J.P(("sx", 80), ("sy", 80), ("sz", 80))).Apply(g, f.Registry);
        new AddNodeOp("lat.graded", "l", Params: J.P(("cell", 8))).Apply(g, f.Registry);
        new ConnectOp("c", "l", "in").Apply(g, f.Registry);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => ev.Evaluate(g, ctx, 1, null, cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(12), $"tardó {sw.Elapsed.TotalSeconds:0.0} s en parar");
    }
}
