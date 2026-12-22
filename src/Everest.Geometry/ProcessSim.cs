using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Everest.Geometry;

/// <summary>The build as a regular grid of cells for the process simulation: 0 empty, 1 part, 2 support. The grid starts at
/// the plate (z = 0) so its bottom nodes are the ones welded to the plate.</summary>
public sealed record ProcGrid(string Path, Vector3 Origin, float H, int Nx, int Ny, int Nz, int PartCells, int SupportCells)
{
    public static ProcGrid Of(GeometryKernel kernel, BuildPlate b, double hParam, int maxCells)
    {
        var parts = b.Parts;
        var sup = b.Supports is { Columns.Count: > 0 } s ? s : null;
        float pen = sup is null ? 0 : (float)sup.Params.Penetration;
        var lo = new Vector3(parts.Min.X, parts.Min.Y, 0);
        var hi = parts.Max;
        double vol = parts.VolumeMm3;
        if (sup is not null)
        {
            lo = Vector3.Min(lo, new Vector3(sup.Columns.Min.X, sup.Columns.Min.Y, 0));
            hi = Vector3.Max(hi, sup.Columns.Max + new Vector3(0, 0, pen));
            for (int k = 0; k < sup.Columns.Count; k++) vol += (sup.Columns.Top[k] - sup.Columns.Bottom[k]) * sup.Columns.H * sup.Columns.H;
        }
        float h = hParam > 0 ? (float)hParam : (float)Math.Cbrt(vol / Math.Max(1000, maxCells));
        h = Math.Max(h, 0.05f);
        int nx = Math.Max(1, (int)Math.Ceiling((hi.X - lo.X) / h)), ny = Math.Max(1, (int)Math.Ceiling((hi.Y - lo.Y) / h)), nz = Math.Max(1, (int)Math.Ceiling(hi.Z / h));
        if ((long)nx * ny * nz > 60_000_000) throw new ArgumentException("La malla de proceso sería enorme: aumenta el tamaño de celda");
        var lab = new byte[(long)nx * ny * nz];
        var sdf = new SdfStack(parts.Voxels);
        int partCells = 0, supCells = 0;
        for (int z = 0; z < nz; z++)
        {
            EvalCancel.Check();
            float zc = (z + 0.5f) * h;
            float[]? img = zc >= parts.Min.Z - sdf.H && zc <= parts.Max.Z + sdf.H ? sdf.SliceAt(zc) : null;
            int pc = 0, sc = 0;
            Parallel.For(0, ny, () => (0, 0), (y, _, acc) =>
            {
                float yc = lo.Y + (y + 0.5f) * h;
                int py = (int)MathF.Round((yc - sdf.Y0) / sdf.H);
                for (int x = 0; x < nx; x++)
                {
                    float xc = lo.X + (x + 0.5f) * h;
                    long i = ((long)z * ny + y) * nx + x;
                    if (img is not null)
                    {
                        int px = (int)MathF.Round((xc - sdf.X0) / sdf.H);
                        if ((uint)px < (uint)sdf.Nx && (uint)py < (uint)sdf.Ny && img[py * sdf.Nx + px] < 0) { lab[i] = 1; acc.Item1++; continue; }
                    }
                    if (sup is not null && sup.Columns.Find(xc, yc, zc, pen) >= 0) { lab[i] = 2; acc.Item2++; }
                }
                return acc;
            }, acc => { Interlocked.Add(ref pc, acc.Item1); Interlocked.Add(ref sc, acc.Item2); });
            partCells += pc; supCells += sc;
        }
        if (partCells == 0) throw new ArgumentException("La malla de proceso no capta la pieza: reduce el tamaño de celda");
        var path = kernel.NewWorkFile("proceso", ".npy");
        Npy.WriteU8(path, lab, nz, ny, nx);
        return new ProcGrid(path, new Vector3(lo.X, lo.Y, 0), h, nx, ny, nz, partCells, supCells);
    }
}

public static class Npy
{

    public static void WriteU8(string path, byte[] data, int nz, int ny, int nx)
    {
        var header = $"{{'descr': '|u1', 'fortran_order': False, 'shape': ({nz}, {ny}, {nx}), }}";
        int total = 10 + header.Length + 1;
        header = header.PadRight(header.Length + (64 - total % 64) % 64) + "\n";
        using var f = new BinaryWriter(File.Create(path));
        f.Write(new byte[] { 0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0 });
        f.Write((ushort)header.Length);
        f.Write(System.Text.Encoding.ASCII.GetBytes(header));
        f.Write(data);
    }

	public static void WriteF4(string path, float[] data, int nz, int ny, int nx)
	{
		string text = $"{{'descr': '<f4', 'fortran_order': False, 'shape': ({nz}, {ny}, {nx}), }}";
		int num = 10 + text.Length + 1;
		text = text.PadRight(text.Length + (64 - num % 64) % 64) + "\n";
		using BinaryWriter binaryWriter = new BinaryWriter(File.Create(path));
		binaryWriter.Write(new byte[8] { 147, 78, 85, 77, 80, 89, 1, 0 });
		binaryWriter.Write((ushort)text.Length);
		binaryWriter.Write(Encoding.ASCII.GetBytes(text));
		binaryWriter.Write(MemoryMarshal.Cast<float, byte>(data.AsSpan()));
	}


    /// <summary>A little-endian float32 array and its shape.</summary>
    public static (float[] data, int[] shape) ReadF4(string path)
    {
        using var f = new BinaryReader(File.OpenRead(path));
        f.ReadBytes(6);
        int major = f.ReadByte(); f.ReadByte();
        int hl = major == 1 ? f.ReadUInt16() : (int)f.ReadUInt32();
        var header = System.Text.Encoding.ASCII.GetString(f.ReadBytes(hl));
        if (!header.Contains("<f4")) throw new InvalidDataException("Se esperaba float32");
        var s = header[(header.IndexOf('(') + 1)..header.IndexOf(')')];
        var shape = s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
        long n = shape.Aggregate(1L, (a, b) => a * b);
        var bytes = f.ReadBytes((int)(n * 4));
        var data = new float[n];
        Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length);
        return (data, shape);
    }
}


/// <summary>Displacement of the part on the grid nodes (NaN off the part), interpolated anywhere.</summary>
public sealed class DisplacementGrid(float[] d, int[] shape, Vector3 origin, float h)
{
    readonly int nz = shape[0], ny = shape[1], nx = shape[2];

    public static DisplacementGrid Read(string path, ProcGrid g) { var (d, s) = Npy.ReadF4(path); return new(d, s, g.Origin, g.H); }

    Vector3 Node(int x, int y, int z, out bool ok)
    {
        ok = false;
        if ((uint)x >= (uint)nx || (uint)y >= (uint)ny || (uint)z >= (uint)nz) return default;
        long i = (((long)z * ny + y) * nx + x) * 3;
        if (float.IsNaN(d[i])) return default;
        ok = true;
        return new(d[i], d[i + 1], d[i + 2]);
    }

    /// <summary>Trilinear over the corners that carry a value; the nearest valid nodes around when none does.</summary>
    public Vector3 At(Vector3 p)
    {
        var f = (p - origin) / h;
        int x = (int)MathF.Floor(f.X), y = (int)MathF.Floor(f.Y), z = (int)MathF.Floor(f.Z);
        float tx = f.X - x, ty = f.Y - y, tz = f.Z - z;
        Vector3 sum = default; float w = 0;
        for (int c = 0; c < 8; c++)
        {
            int i = c & 1, j = (c >> 1) & 1, k = (c >> 2) & 1;
            var v = Node(x + i, y + j, z + k, out bool ok);
            if (!ok) continue;
            float wc = (i == 1 ? tx : 1 - tx) * (j == 1 ? ty : 1 - ty) * (k == 1 ? tz : 1 - tz) + 1e-6f;
            sum += wc * v; w += wc;
        }
        if (w > 0) return sum / w;
        for (int r = 1; r <= 2; r++)
            for (int k = -r; k <= r + 1; k++) for (int j = -r; j <= r + 1; j++) for (int i = -r; i <= r + 1; i++)
            {
                var v = Node(x + i, y + j, z + k, out bool ok);
                if (ok) { sum += v; w += 1; }
            }
        return w > 0 ? sum / w : Vector3.Zero;
    }
}

public static class ProcessRun
{
    public sealed record Options(double H, int MaxCells, double LayerMm, bool ReleasePlate, bool RemoveSupports, double SupportStiffness, double RecoaterMm);

    public sealed record Result(JsonElement R, SimField Field, ProcGrid Grid, string? UGrid);

    public static Result Run(EvalContext ctx, BuildPlate b, MachineProfile m, Options o, string stage = "final", bool wantGrid = false, IEnumerable<Vector3>? probes = null)
    {
        var kernel = ctx.KernelAs<GeometryKernel>();
        var g = ProcGrid.Of(kernel, b, o.H, o.MaxCells);
        double height = g.Nz * g.H;
        double layer = o.LayerMm > 0 ? o.LayerMm : Math.Max(g.H, height / 30);
        int layerCells = Math.Max(1, (int)Math.Round(layer / g.H));
        var mat = m.Material;
        if (mat.E <= 0) throw new ArgumentException("El material no tiene módulo de Young");
        double alpha = o.SupportStiffness > 0 ? o.SupportStiffness : Math.Clamp(b.Supports?.RelativeDensity ?? 0.3, 0.02, 1);
        var field = kernel.NewWorkFile("resultados", ".evf");
        var args = new Dictionary<string, object>
        {
            ["labels"] = g.Path, ["h"] = g.H, ["origin"] = new[] { g.Origin.X, g.Origin.Y, g.Origin.Z },
            ["E"] = mat.E, ["nu"] = mat.Nu, ["eps_xy"] = m.EpsXY, ["eps_z"] = m.EpsZ, ["support_stiffness"] = alpha,
            ["layer_cells"] = layerCells, ["release_plate"] = o.ReleasePlate, ["remove_supports"] = o.RemoveSupports,
            ["recoater_mm"] = o.RecoaterMm, ["field"] = field, ["vtu"] = Path.ChangeExtension(field, ".vtu"), ["grid_stage"] = stage,
        };
        string? ugrid = null;
        if (wantGrid) { ugrid = kernel.NewWorkFile("proceso", ".npy"); args["ugrid"] = ugrid; }
        if (probes is not null) args["probes"] = probes.Select(p => new[] { p.X, p.Y, p.Z }).ToArray();
        var r = Engine.Shared.Call("proc.simulate", args);
        return new Result(r, new SimField(field) { VtuPath = Path.ChangeExtension(field, ".vtu") }, g, ugrid);
    }

    public static void Metrics(NodeOutputs o, Result res, MachineProfile m, Options opt)
    {
        var r = res.R;
        double D(string k) => r.GetProperty(k).GetDouble();
        o.Metrics["max_displacement_build_mm"] = Math.Round(D("max_displacement_build_mm"), 4);
        if (opt.ReleasePlate) o.Metrics["max_displacement_cut_mm"] = Math.Round(D("max_displacement_cut_mm"), 4);
        o.Metrics["max_displacement_mm"] = Math.Round(D("max_displacement_final_mm"), 4);
        o.Metrics["max_residual_stress_mpa"] = Math.Round(D("max_residual_stress_mpa"), 1);
        if (m.Material.Yield > 0) o.Metrics["residual_vs_yield_pct"] = Math.Round(100 * D("max_residual_stress_mpa") / m.Material.Yield, 1);
        if (D("max_support_stress_mpa") > 0) o.Metrics["max_support_stress_mpa"] = Math.Round(D("max_support_stress_mpa"), 1);
        o.Metrics["max_recoater_rise_mm"] = Math.Round(D("max_recoater_rise_mm"), 4);
        o.Metrics["recoater_risk_layers"] = r.GetProperty("recoater_risk_layers").GetInt32();
        o.Metrics["elements"] = r.GetProperty("elements").GetInt32();
        o.Metrics["sim_layers"] = r.GetProperty("steps").GetInt32();
        o.Metrics["cell_mm"] = Math.Round(res.Grid.H, 3);
        o.Metrics["inherent_strain_permil"] = Math.Round(-m.EpsXY * 1000, 3);
    }

    public static readonly ParamDef[] SimParams =
    [
        new("cells", "Detalle (celdas)", ParamKind.Integer, 50000, 2000, 2_000_000,
            Help: "Número aproximado de celdas de pieza y soporte. 20 000: tanteo rápido. 50 000: trabajo. 200 000: fino (varios minutos)"),
        new("h", "Tamaño de celda", ParamKind.Length, 0, 0, Help: "mm. 0 = el que sale del detalle"),
        new("layer", "Capa de cálculo", ParamKind.Length, 0, 0, Help: "mm que se activan de golpe (agrupa muchas capas reales). 0 = automático, unas 30 capas de cálculo"),
        new("support_k", "Rigidez de soportes", ParamKind.Number, 0, 0, 1, Help: "Fracción de la rigidez del metal. 0 = la de la densidad de los soportes"),
        new("recoater", "Tolerancia de la rasqueta", ParamKind.Length, 0.1, 0.001, 5,
            Help: "mm que una capa puede levantarse antes de rozar la rasqueta. Rígida ~0,05–0,1; blanda (goma, cepillo) tolera más"),
    ];

    public static Options Read(NodeInputs i, bool release, bool remove) =>
        new(i.P("h"), (int)i.P("cells"), i.P("layer"), release, remove, i.P("support_k"), i.P("recoater"));
}

public sealed class ProcessSimNode : NodeType
{
	public override bool Heavy => true;

    public override string Id => "proc.simulate";

    public override string Label => "Simulación de proceso";

    public override string Category => "Proceso";

    public override string DefaultGroup => "fabricacion";

    public override string Description =>
        "Predice cuánto se deforma la pieza al imprimirla, al cortarla de la placa y al quitarle los soportes, la tensión residual, si una capa se levanta contra la rasqueta y cuánto trabajan los soportes. Método de deformación inherente capa a capa (como la simulación rápida de las herramientas comerciales). Sin calibrar sirve para comparar orientaciones y soportes; con la deformación del nodo «Calibración», para predecir milímetros. El material es elástico: tensiones por encima del límite elástico indican que esa zona plastifica (o que el soporte rompe), no un valor real. Ejemplo: brida sobre bloques de soporte, 50 000 celdas.";


    public override IReadOnlyList<ParamDef> Params =>
    [
        new("release", "Cortar de la placa", ParamKind.Bool, 1, Help: "Simula el corte de la placa (se liberan sus reacciones)"),
        new("remove", "Quitar soportes", ParamKind.Bool, 1, Help: "Simula la retirada de los soportes"),
        .. ProcessRun.SimParams,
    ];


    public override IReadOnlyList<PortDef> Inputs => [new("build", "Placa", PortTypes.Build), new("machine", "Máquina", PortTypes.Machine, Optional: true)];

    public override IReadOnlyList<PortDef> Outputs => [new("field", "Resultados", PortTypes.Field)];


    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var b = i.Port<BuildPlate>("build");
        var m = i.Opt<MachineProfile>("machine") ?? b.Machine;
        var opt = ProcessRun.Read(i, i.P("release") >= 0.5, i.P("remove") >= 0.5);
        var res = ProcessRun.Run(ctx, b, m, opt);
        var o = new NodeOutputs();
        o.Values["field"] = res.Field;
        ProcessRun.Metrics(o, res, m, opt);
        o.Metrics["calibrated"] = m.Calibrated ? 1 : 0;
        return o;
    }
}


public sealed class HeatNode : NodeType
{
    public override string Id => "proc.heat";
    public override string Label => "Acumulación de calor";
    public override string Category => "Proceso";
    public override string DefaultGroup => "fabricacion";
    public override string Description =>
        "Mapa rápido (segundos) de dónde se acumula el calor: zonas con poco material debajo para evacuarlo (voladizos, paredes finas que sostienen zonas gruesas, cambios bruscos de sección). Índice de 0 (bien conectado con la placa) a 1 (nada debajo). Útil para decidir soportes macizos de disipación o cambiar la orientación. Ejemplo: profundidad 5 mm, cono a 45°.";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("depth", "Profundidad", ParamKind.Length, 5, 0.5, 50, Help: "mm por debajo de cada punto en los que se mira cuánto material hay"),
        new("angle", "Apertura del cono", ParamKind.Angle, 45, 5, 80, Help: "Cuánto se abre hacia abajo la zona que conduce el calor, desde la vertical"),
        new("support_weight", "Conducción de soportes", ParamKind.Number, 0.3, 0, 1, Help: "Cuánto conducen los soportes respecto al metal macizo"),
        new("threshold", "Umbral de riesgo", ParamKind.Number, 0.5, 0, 1, Help: "Índice a partir del cual una zona cuenta como en riesgo"),
        new("cells", "Detalle (celdas)", ParamKind.Integer, 400000, 5000, 5_000_000, Help: "Celdas de pieza y soporte"),
        new("h", "Tamaño de celda", ParamKind.Length, 0, 0, Help: "mm. 0 = el que sale del detalle"),
    ];

    public override IReadOnlyList<PortDef> Inputs => [new("build", "Placa", PortTypes.Build)];
    public override IReadOnlyList<PortDef> Outputs => [new("field", "Resultados", PortTypes.Field)];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var b = i.Port<BuildPlate>("build");
        var kernel = ctx.KernelAs<GeometryKernel>();
        var g = ProcGrid.Of(kernel, b, i.P("h"), (int)i.P("cells"));
        var field = kernel.NewWorkFile("resultados", ".evf");
        var r = Engine.Shared.Call("proc.heat", new Dictionary<string, object>
        {
            ["labels"] = g.Path, ["h"] = g.H, ["origin"] = new[] { g.Origin.X, g.Origin.Y, g.Origin.Z },
            ["depth"] = i.P("depth"), ["angle"] = i.P("angle"), ["support_weight"] = i.P("support_weight"),
            ["threshold"] = i.P("threshold"), ["field"] = field,
        });
        var o = new NodeOutputs();
        o.Values["field"] = new SimField(field);
        o.Metrics["heat_risk_pct"] = Math.Round(r.GetProperty("risk_pct").GetDouble(), 2);
        o.Metrics["heat_max_index"] = Math.Round(r.GetProperty("max_index").GetDouble(), 3);
        o.Metrics["cell_mm"] = Math.Round(g.H, 3);
        return o;
    }
}

/// <summary>
/// Calibration coupon: a beam on a solid block at one end and block supports along the rest. Printed and with the
/// supports cut (still on the plate), its free end lifts; the measured lift fixes the inherent strain, because the
/// simulated lift is proportional to it.
/// </summary>
public sealed class CalibrationNode : NodeType
{
	public override bool Heavy => true;

    public override string Id => "proc.calibrate";

    public override string Label => "Calibración";

    public override string Category => "Proceso";

    public override string DefaultGroup => "fabricacion";

    public override string Description =>
        "Probeta en voladizo para calibrar la simulación de proceso con tu máquina y tu material. 1) Exporta la placa de la probeta e imprímela. 2) Con la probeta aún en la placa, corta los soportes (hilo o sierra) y mide cuánto sube la punta libre respecto al modelo. 3) Escribe esa medida aquí: sale la deformación inherente calibrada (pásala a «Máquina y material» o conecta la salida «Máquina» a la simulación). Ejemplo: viga de 60 × 10 × 2 mm sobre 8 mm de soporte.";


    public override IReadOnlyList<ParamDef> Params =>
    [
        new("length", "Largo de la viga", ParamKind.Length, 60, 10, 300),
        new("width", "Ancho", ParamKind.Length, 10, 2, 100),
        new("thickness", "Espesor de la viga", ParamKind.Length, 2, 0.5, 20),
        new("height", "Altura de soporte", ParamKind.Length, 8, 1, 100, Help: "mm de soporte bajo la viga (y altura del bloque macizo del extremo)"),
        new("block", "Largo del bloque", ParamKind.Length, 10, 2, 100, Help: "mm del extremo macizo, soldado a la placa"),
        new("measured", "Subida medida de la punta", ParamKind.Length, 0, 0, 50,
            Help: "mm que sube el extremo libre tras cortar los soportes (pieza aún en la placa). 0 = aún sin medir: la salida «Máquina» queda igual"),
        new("spacing", "Separación de soportes", ParamKind.Length, 1, 0.3, 10),
        .. ProcessRun.SimParams,
    ];


    public override IReadOnlyList<PortDef> Inputs => [new("machine", "Máquina", PortTypes.Machine, Optional: true)];

    public override IReadOnlyList<PortDef> Outputs =>
        [new("build", "Placa de la probeta", PortTypes.Build), new("machine", "Máquina calibrada", PortTypes.Machine), new("field", "Resultados", PortTypes.Field)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		MachineProfile machineProfile = Prep.Machine(ctx, i);
		Library library = Prep.Lib(ctx);
		float num = (float)i.P("length");
		float num2 = (float)i.P("width");
		float num3 = (float)i.P("thickness");
		float num4 = (float)i.P("height");
		float num5 = (float)i.P("block");
		if (num5 >= num)
		{
			throw new ArgumentException("El bloque debe ser más corto que la viga");
		}
		if (num > machineProfile.SizeX - 10f || num2 > machineProfile.SizeY - 10f)
		{
			throw new ArgumentException("La probeta no cabe en la placa");
		}
		float num6 = machineProfile.SizeX / 2f - num / 2f;
		float num7 = machineProfile.SizeY / 2f - num2 / 2f;
		using Mesh m = new Mesh(library);
		Box(m, new Vector3(num6, num7, 0f), new Vector3(num6 + num5, num7 + num2, num4 + num3));
		Box(m, new Vector3(num6 + num5, num7, num4), new Vector3(num6 + num, num7 + num2, num4 + num3));
		Voxels voxels = new Voxels(library);
		voxels.PkRenderMesh(m);
		Solid solid = new Solid(voxels);
		SupportParams p = SupportParams.Default(machineProfile.CritAngleDeg) with
		{
			OnlyPlate = true,
			SpacingX = i.P("spacing"),
			SpacingY = i.P("spacing"),
			FragInterval = 0.0
		};
		BuildPlate buildPlate = new BuildPlate
		{
			Machine = machineProfile,
			Items = Lista.De<Solid>(solid),
			Parts = solid,
			Supports = SupportSet.Build(library, solid, p)
		};
		ProcessRun.Options o = ProcessRun.Read(i, release: false, remove: true);
		Vector3 item = new Vector3(num6 + num, num7 + num2 / 2f, num4 + num3);
		ProcessRun.Result result = ProcessRun.Run(ctx, buildPlate, machineProfile, o, "final", wantGrid: false, Lista.De<Vector3>(item));
		double num8 = result.R.GetProperty("probes")[0].GetProperty("final")[2].GetDouble();
		NodeOutputs nodeOutputs = new NodeOutputs();
		nodeOutputs.Values["build"] = buildPlate;
		nodeOutputs.Values["field"] = result.Field;
		nodeOutputs.Metrics["predicted_tip_rise_mm"] = Math.Round(num8, 4);
		nodeOutputs.Metrics["inherent_strain_permil"] = Math.Round((0.0 - machineProfile.EpsXY) * 1000.0, 4);
		double num9 = i.P("measured");
		if (num9 > 0.0 && Math.Abs(num8) > 1E-09)
		{
			double num10 = num9 / num8;
			MachineProfile machineProfile2 = machineProfile with
			{
				EpsXY = machineProfile.EpsXY * num10,
				EpsZ = machineProfile.EpsZ * num10,
				Calibrated = true
			};
			nodeOutputs.Values["machine"] = machineProfile2;
			nodeOutputs.Metrics["calibrated_strain_permil"] = Math.Round((0.0 - machineProfile2.EpsXY) * 1000.0, 4);
			nodeOutputs.Metrics["calibration_scale"] = Math.Round(num10, 4);
		}
		else
		{
			nodeOutputs.Values["machine"] = machineProfile;
		}
		return nodeOutputs;
	}


    static void Box(Mesh m, Vector3 lo, Vector3 hi)
    {
        Vector3 C(int x, int y, int z) => new(x == 0 ? lo.X : hi.X, y == 0 ? lo.Y : hi.Y, z == 0 ? lo.Z : hi.Z);
        void Q(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { m.nAddTriangle(a, b, c); m.nAddTriangle(a, c, d); }
        Q(C(0, 0, 0), C(0, 1, 0), C(1, 1, 0), C(1, 0, 0)); Q(C(0, 0, 1), C(1, 0, 1), C(1, 1, 1), C(0, 1, 1));
        Q(C(0, 0, 0), C(1, 0, 0), C(1, 0, 1), C(0, 0, 1)); Q(C(1, 0, 0), C(1, 1, 0), C(1, 1, 1), C(1, 0, 1));
        Q(C(1, 1, 0), C(0, 1, 0), C(0, 1, 1), C(1, 1, 1)); Q(C(0, 1, 0), C(0, 0, 0), C(0, 0, 1), C(0, 1, 1));
    }
}


/// <summary>
/// Distortion compensation: the part is pre-deformed against the simulated distortion and simulated again, a few times,
/// so that after printing (and cutting, and removing the supports) it ends up where the design is. The supports are
/// regenerated for every pre-deformed shape with the same settings.
/// </summary>
public sealed class PredeformNode : NodeType
{
	private static readonly ParamOption[] Stages = new ParamOption[3]
	{
		new ParamOption("final", "Final (sin placa ni soportes)"),
		new ParamOption("corte", "Tras cortar de la placa (con soportes)"),
		new ParamOption("placa", "En la placa")
	};

	public override bool Heavy => true;

    public override string Id => "proc.predeform";

    public override string Label => "Predeformar";

    public override string Category => "Proceso";

    public override string DefaultGroup => "fabricacion";

    public override string Description =>
        "Compensa la deformación: deforma la pieza al revés de lo que predice la simulación de proceso y repite hasta que la pieza impresa queda en la forma del diseño. Los soportes se rehacen para cada forma. Sale la pieza predeformada (vóxel) para imprimir y cuánto se desvía antes y después de compensar. Ejemplo: 2 iteraciones, factor 1, compensar el estado final.";


    public override IReadOnlyList<ParamDef> Params =>
    [
        new("iterations", "Iteraciones", ParamKind.Integer, 2, 1, 8, Help: "Cada una es una simulación. 2–3 suele bastar"),
        new("factor", "Factor", ParamKind.Number, 1, 0.1, 2, Help: "Fracción de la deformación que se compensa en cada paso. 1 = toda; menos de 1 si oscila"),
        new("stage", "Estado a compensar", ParamKind.Text, 0, DefaultText: "final", Options: Stages,
            Help: "Qué forma debe coincidir con el diseño: la pieza suelta al final, tras el corte (si se trata térmicamente con soportes) o aún en la placa"),
        new("verify", "Comprobar", ParamKind.Bool, 1, Help: "Simula una vez más la pieza compensada para dar la desviación que queda"),
        .. ProcessRun.SimParams,
    ];


    public override IReadOnlyList<PortDef> Inputs => [new("build", "Placa", PortTypes.Build), new("machine", "Máquina", PortTypes.Machine, Optional: true)];

    public override IReadOnlyList<PortDef> Outputs =>
        [new("out", "Pieza predeformada", SolidNode.SolidType), new("build", "Placa predeformada", PortTypes.Build), new("field", "Resultados", PortTypes.Field)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		BuildPlate b = i.Port<BuildPlate>("build");
		MachineProfile m = i.Opt<MachineProfile>("machine") ?? b.Machine;
		Library lib = Prep.Lib(ctx);
		string text = ((i.T("stage") == "") ? "final" : i.T("stage"));
		ProcessRun.Options o = ProcessRun.Read(i, text != "placa", text == "final");
		int nv;
		Vector3[] v0;
		Triangle[] tris;
		Vector3[] U;
		using (Mesh mesh = Prep.MeshOf(lib, b.Parts))
		{
			nv = mesh.nVertexCount();
			int num = mesh.nTriangleCount();
			v0 = new Vector3[nv];
			for (int j = 0; j < nv; j++)
			{
				v0[j] = mesh.vecVertexAt(j);
			}
			tris = new Triangle[num];
			for (int k = 0; k < num; k++)
			{
				tris[k] = mesh.oTriangleAt(k);
			}
			U = new Vector3[nv];
			double num2 = i.P("factor");
			double num3 = 0.0;
			double num4 = double.NaN;
			ProcessRun.Result result = null;
			BuildPlate b2 = b;
			int num5 = (int)i.P("iterations");
			for (int l = 0; l < num5; l++)
			{
				EvalCancel.Check();
				if (l > 0)
				{
					b2 = Rebuild(Warp());
				}
				result = ProcessRun.Run(ctx, b2, m, o, text, wantGrid: true);
				DisplacementGrid displacementGrid = DisplacementGrid.Read(result.UGrid, result.Grid);
				double num6 = 0.0;
				for (int n = 0; n < nv; n++)
				{
					Vector3 vector = displacementGrid.At(v0[n] - U[n]) - U[n];
					num6 = Math.Max(num6, vector.Length());
					U[n] += (float)num2 * vector;
				}
				if (l == 0)
				{
					num3 = num6;
				}
			}
			Solid solid = Warp();
			b2 = Rebuild(solid);
			if (i.P("verify") >= 0.5)
			{
				result = ProcessRun.Run(ctx, b2, m, o, text, wantGrid: true);
				DisplacementGrid displacementGrid2 = DisplacementGrid.Read(result.UGrid, result.Grid);
				num4 = 0.0;
				for (int num7 = 0; num7 < nv; num7++)
				{
					num4 = Math.Max(num4, (displacementGrid2.At(v0[num7] - U[num7]) - U[num7]).Length());
				}
			}
			NodeOutputs nodeOutputs = new NodeOutputs();
			nodeOutputs.Values["out"] = solid;
			nodeOutputs.Values["build"] = b2;
			nodeOutputs.Values["field"] = result.Field;
			nodeOutputs.Metrics["volume_mm3"] = Math.Round(solid.VolumeMm3, 1);
			nodeOutputs.Metrics["deviation_before_mm"] = Math.Round(num3, 4);
			if (!double.IsNaN(num4))
			{
				nodeOutputs.Metrics["deviation_after_mm"] = Math.Round(num4, 4);
				nodeOutputs.Metrics["improvement_pct"] = ((num3 > 0.0) ? Math.Round(100.0 * (1.0 - num4 / num3), 1) : 0.0);
			}
			nodeOutputs.Metrics["max_compensation_mm"] = Math.Round(U.Max((Vector3 u) => u.Length()), 4);
			return nodeOutputs;
		}
		BuildPlate Rebuild(Solid p)
		{
			BuildPlate buildPlate = b;
			SupportSet supports = b.Supports;
			return buildPlate.With(p, (supports != null) ? SupportSet.Build(lib, p, supports.Params) : null);
		}
		Solid Warp()
		{
			using Mesh mesh2 = new Mesh(lib);
			for (int num8 = 0; num8 < nv; num8++)
			{
				mesh2.nAddVertex(v0[num8] - U[num8]);
			}
			Triangle[] array = tris;
			for (int num9 = 0; num9 < array.Length; num9++)
			{
				Triangle triangle = array[num9];
				mesh2.nAddTriangle(triangle.A, triangle.B, triangle.C);
			}
			Voxels voxels = new Voxels(lib);
			voxels.PkRenderMesh(mesh2);
			return new Solid(voxels);
		}
	}
}


public static class PrepNodes
{
    public static void Register(NodeRegistry r)
    {
        r.Add(new MachineNode());
        r.Add(new OrientNode());
        r.Add(new BuildPlateNode());
        r.Add(new SupportsNode());
        r.Add(new SliceNode());
        r.Add(new ProcessSimNode());
        r.Add(new HeatNode());
        r.Add(new CalibrationNode());
        r.Add(new PredeformNode());
    }
}
