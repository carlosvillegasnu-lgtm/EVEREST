using Everest.Core;
using Everest.Geometry;
using Xunit;
using Xunit.Abstractions;

namespace Everest.Tests;

/// <summary>Build preparation and process simulation: placement, orientation, supports, slicing to CLI, inherent strain.</summary>
[Collection("geo")]
public class PrepTests(Fixture f, ITestOutputHelper log)
{
    (Evaluator ev, EvalContext ctx, DesignGraph g) Setup(string vox = "0.3")
    {
        f.Kernel.WorkDir = Path.Combine(Path.GetTempPath(), "everest-test-trabajo");
        var g = new DesignGraph { Settings = { ["voxel_mm"] = vox, ["material"] = "in718" } };
        return (new Evaluator(f.Registry), new EvalContext(g.Settings, f.Kernel), g);
    }
    void Add(DesignGraph g, params GraphOp[] ops) { foreach (var o in ops) o.Apply(g, f.Registry); }
    static AddNodeOp Node(string type, string id, string? texts = null, params (string, object)[] p)
    {
        var ps = J.P(p);
        if (texts is not null) foreach (var kv in texts.Split('|')) { var x = kv.Split('=', 2); ps[x[0]] = System.Text.Json.JsonSerializer.SerializeToElement(x[1]); }
        return new AddNodeOp(type, id, Params: ps);
    }
    static NodeResult Ok(EvalReport rep, string id)
    {
        var r = rep.For(id)!;
        Assert.True(r.Status is NodeStatus.Computed or NodeStatus.Cached, $"{id}: {r.Error}");
        return r;
    }
    void Dump(NodeResult r) => log.WriteLine(r.Node + ": " + string.Join(", ", r.Metrics.Select(kv => $"{kv.Key}={kv.Value}")));

    /// <summary>A T: a 10 × 10 × 10 stem under a 40 × 10 × 3 top. The two 15 × 10 wings need support, nothing else does.</summary>
    void Tee(DesignGraph g)
    {
        Add(g, Node("geo.box", "stem", null, ("sx", 10), ("sy", 10), ("sz", 10)),
            Node("geo.box", "top", null, ("sx", 40), ("sy", 10), ("sz", 3), ("z", 10)),
            Node("geo.union", "tee"), new ConnectOp("stem", "tee", "a"), new ConnectOp("top", "tee", "b"));
    }

    [Fact]
    public void OrientationLaysATiltedPlateFlat()
    {
        var (ev, ctx, g) = Setup("0.4");
        Add(g, Node("geo.box", "p", null, ("sx", 40), ("sy", 20), ("sz", 4)),
            Node("geo.transform", "tilt", null, ("rx", 35), ("ry", 20)), new ConnectOp("p", "tilt", "in"),
            Node("proc.orient", "o"), new ConnectOp("tilt", "o", "part"),
            Node("proc.build", "b", null, ("lift", 0)), new ConnectOp("o", "b", "part"));
        var rep = ev.Evaluate(g, ctx, 1);
        var o = Ok(rep, "o"); Dump(o);
        var b = Ok(rep, "b"); Dump(b);
        Assert.InRange(b.Metrics["build_height_mm"], 3.4, 4.8); // lying flat again: 4 mm high
        Assert.True(o.Metrics["support_estimate_mm3"] < 0.05 * o.Metrics["support_estimate_before_mm3"]);
    }

    [Fact]
    public void SupportsGoOnlyUnderTheOverhangs()
    {
        var (ev, ctx, g) = Setup();
        Tee(g);
        Add(g, Node("proc.build", "b", null, ("lift", 0)), new ConnectOp("tee", "b", "part"),
            Node("proc.supports", "s"), new ConnectOp("b", "s", "build"));
        var rep = ev.Evaluate(g, ctx, 1);
        var s = Ok(rep, "s"); Dump(s);
        Assert.InRange(s.Metrics["support_contact_mm2"], 300 * 0.85, 300 * 1.15); // the two wings, 2 × 15 × 10
        Assert.InRange(s.Metrics["support_max_height_mm"], 9.5, 10.5);
        Assert.Equal(0, s.Metrics["support_on_part_pct"]);
        Assert.True(s.Metrics["support_volume_mm3"] > 0 && s.Metrics["support_volume_mm3"] < s.Metrics["support_region_mm3"]);
    }

    [Fact]
    public void BuildPlacesCopiesOnThePlateAndChecksTheyFit()
    {
        var (ev, ctx, g) = Setup("0.5");
        Add(g, Node("geo.box", "p", null, ("sx", 50), ("sy", 30), ("sz", 10)),
            Node("proc.machine", "m", "preset=m125"),
            Node("proc.build", "b", null, ("copies", 4), ("lift", 3), ("margin", 5)), new ConnectOp("p", "b", "part"), new ConnectOp("m", "b", "machine"));
        var rep = ev.Evaluate(g, ctx, 1);
        var b = Ok(rep, "b"); Dump(b);
        Assert.Equal(4, b.Metrics["parts"]);
        Assert.InRange(b.Metrics["build_height_mm"], 12.5, 13.5);
        Assert.InRange(b.Metrics["volume_mm3"], 4 * 15000 * 0.97, 4 * 15000 * 1.03);
        // nine do not fit on a 125 mm plate
        Add(g, new SetParamsOp("b", J.P(("copies", 9))));
        Assert.Equal(NodeStatus.Error, ev.Evaluate(g, ctx, 2).For("b")!.Status);
    }

    [Fact]
    public void SlicingWritesACliThatMatchesThePart()
    {
        var (ev, ctx, g) = Setup("0.25");
        Add(g, Node("geo.box", "p", null, ("sx", 20), ("sy", 20), ("sz", 10)),
            Node("proc.build", "b", null, ("lift", 3)), new ConnectOp("p", "b", "part"),
            Node("proc.supports", "s"), new ConnectOp("b", "s", "build"),
            Node("proc.slice", "alt"), new ConnectOp("s", "alt", "build"),
            Node("proc.slice", "isl", "strategy=islas", ("cell", 5)), new ConnectOp("s", "isl", "build"));
        var rep = ev.Evaluate(g, ctx, 1);
        var a = Ok(rep, "alt"); Dump(a);
        var i = Ok(rep, "isl"); Dump(i);
        Assert.Equal(325, a.Metrics["layers"]);                    // 13 mm / 40 µm
        Assert.True(a.Metrics["cli_check_error_pct"] < 1.5, "CLI area check");
        // hatch: inner square (20 − 2·(0.05 + 0.05))² every 0.1 mm, 250 layers of part
        double expect = Math.Pow(20 - 0.2, 2) / 0.1 * 250 / 1000;
        Assert.InRange(a.Metrics["hatch_length_m"], expect * 0.95, expect * 1.05);
        Assert.InRange(i.Metrics["hatch_length_m"], expect * 0.93, expect * 1.05);
        Assert.True(a.Metrics["support_length_m"] > 1);
        Assert.InRange(a.Metrics["build_time_h"], 0.5, 5);
    }

    [Fact]
    public void CalibrationCouponCurlsUpAndScalesLinearly()
    {
        var (ev, ctx, g) = Setup("0.3");
        Add(g, Node("proc.calibrate", "c", null, ("cells", 20000)));
        var rep = ev.Evaluate(g, ctx, 1);
        var c = Ok(rep, "c"); Dump(c);
        double rise = c.Metrics["predicted_tip_rise_mm"];
        Assert.True(rise > 0.01, "the free end lifts when the supports are cut");
        Add(g, new SetParamsOp("c", J.P(("measured", 2 * rise))));
        var c2 = Ok(ev.Evaluate(g, ctx, 2), "c"); Dump(c2);
        Assert.InRange(c2.Metrics["calibration_scale"], 1.99, 2.01);
        Assert.InRange(c2.Metrics["calibrated_strain_permil"], 2 * c.Metrics["inherent_strain_permil"] * 0.99, 2 * c.Metrics["inherent_strain_permil"] * 1.01);
    }

    [Fact]
    public void ProcessSimulationHeatMapAndCompensation()
    {
        var (ev, ctx, g) = Setup("0.3");
        Tee(g);
        Add(g, Node("proc.build", "b", null, ("lift", 2)), new ConnectOp("tee", "b", "part"),
            Node("proc.supports", "s"), new ConnectOp("b", "s", "build"),
            Node("proc.simulate", "sim", null, ("cells", 25000)), new ConnectOp("s", "sim", "build"),
            Node("proc.heat", "heat", null, ("cells", 150000)), new ConnectOp("b", "heat", "build"),
            Node("proc.predeform", "pre", null, ("cells", 25000), ("iterations", 2)), new ConnectOp("s", "pre", "build"));
        var rep = ev.Evaluate(g, ctx, 1);
        var sim = Ok(rep, "sim"); Dump(sim);
        var heat = Ok(rep, "heat"); Dump(heat);
        var pre = Ok(rep, "pre"); Dump(pre);
        Assert.True(sim.Metrics["max_displacement_mm"] > 0.005);
        Assert.True(sim.Metrics["max_residual_stress_mpa"] > 10);
        Assert.True(heat.Metrics["heat_max_index"] > 0.6, "the unsupported wings have little below them");
        Assert.True(pre.Metrics["improvement_pct"] > 40, $"compensation: {pre.Metrics["deviation_before_mm"]} → {pre.Metrics.GetValueOrDefault("deviation_after_mm")}");
    }
}
