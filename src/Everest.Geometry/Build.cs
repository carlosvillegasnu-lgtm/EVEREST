using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>
/// A machine with its material and process values: build volume, layer, critical angle, scan speeds for the build-time
/// estimate and the inherent strain of the process simulation. Generic, public values by default; every one editable.
/// The inherent strain is the shrinkage a freshly built layer carries; without calibration it is the theoretical value
/// (the shrinkage that leaves a fully restrained layer at yield), which is an upper bound.
/// </summary>
public sealed record MachineProfile(string Name, float SizeX, float SizeY, float SizeZ, Material Material, double LayerMm, double CritAngleDeg, double HatchMm, double ContourOffsetMm, double VHatch, double VContour, double VSupport, double RecoatS, int Lasers, double EpsXY, double EpsZ, bool Calibrated, double PowerW = 280.0)
{

    /// <summary>−(1 − ν)·σy/E: a fully restrained layer that shrinks to yield. Negative = contraction.</summary>
    public static double TheoreticalStrain(Material m) => m.E > 0 && m.Yield > 0 ? -(1 - m.Nu) * m.Yield / m.E : -0.003;


    public static MachineProfile Default(Material m) =>
        new("Media 250 × 250 × 325", 250, 250, 325, m, 0.04, 45, 0.10, 0.05, 1000, 600, 1500, 9, 1, TheoreticalStrain(m), 0, false);
}


/// <summary>Parts placed on the plate (each one a body in plate coordinates: the plate top is z = 0, its corner is x = y = 0),
/// optionally with their supports. The plate keeps the parts as they are: downstream nodes add supports, layers, simulation.</summary>
public sealed class BuildPlate
{

    public required MachineProfile Machine { get; init; }

    public required IReadOnlyList<Solid> Items { get; init; }

    /// <summary>All parts as one body (what supports, slicing and simulation work on).</summary>
    public required Solid Parts { get; init; }

    public SupportSet? Supports { get; init; }

	public Vector3 Min
	{
		get
		{
			SupportSet supports = Supports;
			if (supports != null)
			{
				SupportColumns columns = supports.Columns;
				if (columns != null && columns.Count > 0)
				{
					return Vector3.Min(Parts.Min, supports.Min);
				}
			}
			return Parts.Min;
		}
	}

	public Vector3 Max
	{
		get
		{
			SupportSet supports = Supports;
			if (supports != null)
			{
				SupportColumns columns = supports.Columns;
				if (columns != null && columns.Count > 0)
				{
					return Vector3.Max(Parts.Max, supports.Max);
				}
			}
			return Parts.Max;
		}
	}


    public BuildPlate With(SupportSet? s) => new() { Machine = Machine, Items = Items, Parts = Parts, Supports = s };

    public BuildPlate With(Solid parts, SupportSet? s) => new() { Machine = Machine, Items = [parts], Parts = parts, Supports = s };
}


internal static class Prep
{

    public static float Voxel(EvalContext ctx) => float.Parse(ctx.Settings["voxel_mm"], CultureInfo.InvariantCulture);

    public static Library Lib(EvalContext ctx) => ctx.KernelAs<GeometryKernel>().LibraryFor(Voxel(ctx));


    public static Material ProjectMaterial(EvalContext ctx) =>
        ctx.Settings.TryGetValue("material", out var id) ? Materials.Get(id) : Materials.All[0];


    public static MachineProfile Machine(EvalContext ctx, NodeInputs i, string port = "machine") =>
        i.Opt<MachineProfile>(port) ?? MachineProfile.Default(ProjectMaterial(ctx));


    /// <summary>Any body as voxels (an exact STEP part is converted once and cached by the shape).</summary>
    public static Solid AsSolid(EvalContext ctx, object part) => part switch
    {
        Solid s => s,
        BrepShape b => b.ToSolid(Lib(ctx), Voxel(ctx)),
        _ => throw new ArgumentException("Se esperaba una pieza"),
    };

	public static Mesh MeshOf(Library lib, Solid s)
	{
		TriSurface source = s.Source;
		if (source != null)
		{
			Mesh mesh = new Mesh(lib);
			for (int i = 0; i < source.A.Length; i++)
			{
				mesh.nAddTriangle(in source.A[i], in source.B[i], in source.C[i]);
			}
			return mesh;
		}
		return s.Voxels.PkMesh();
	}

	public static Solid Transformed(Library lib, Solid s, Matrix4x4 m)
	{
		using Mesh mesh = MeshOf(lib, s);
		using Mesh m2 = mesh.mshCreateTransformed(m);
		Voxels voxels = new Voxels(lib);
		voxels.PkRenderMesh(m2);
		return new Solid(voxels);
	}

	public static Solid Union(Library lib, IReadOnlyList<Solid> parts)
	{
		if (parts.Count == 1)
		{
			return parts[0];
		}
		Voxels voxels = parts[0].Voxels.PkDuplicate();
		foreach (Solid item in parts.Skip(1))
		{
			voxels.PkAdd(item.Voxels);
		}
		return new Solid(voxels);
	}
}


public sealed class MachineNode : NodeType
{
	private static readonly ParamOption[] Presets = new ParamOption[5]
	{
		new ParamOption("m250", "Media 250 × 250 × 325 mm"),
		new ParamOption("m400", "Grande 400 × 400 × 400 mm"),
		new ParamOption("m125", "Pequeña 125 × 125 × 125 mm"),
		new ParamOption("m600", "Muy grande 600 × 600 × 600 mm"),
		new ParamOption("personal", "Personalizada (medidas abajo)")
	};

    public override string Id => "proc.machine";

    public override string Label => "Máquina y material";

    public override string Category => "Preparación";

    public override string DefaultGroup => "fabricacion";

    public override IReadOnlyList<string> UsesSettings => ["material"];

    public override string Description =>
        "Ficha de la máquina y del material: volumen de construcción, capa, ángulo crítico, velocidades (para el tiempo) y la deformación inherente de la simulación de proceso. Valores genéricos y públicos por defecto; cámbialos por los de tu máquina. Ejemplo: máquina media, Ti-6Al-4V, capa de 30 µm.";


    static IReadOnlyList<ParamOption> MaterialOptions =>
        [new("proyecto", "El del proyecto"), .. Materials.All.Select(m => new ParamOption(m.Id, m.Name))];

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[17];
			IReadOnlyList<ParamOption> presets = Presets;
			array[0] = new ParamDef("preset", "Máquina", ParamKind.Text, 0.0, null, null, "Tamaño de la placa y altura máxima. Genéricas: elige la que se parezca a la tuya o «Personalizada»", "m250", presets);
			array[1] = new ParamDef("sx", "Placa X", ParamKind.Length, 0.0, 0.0, null, "mm. Solo con «Personalizada» (0 = la de la máquina elegida)");
			array[2] = new ParamDef("sy", "Placa Y", ParamKind.Length, 0.0, 0.0, null, "mm. Solo con «Personalizada»");
			array[3] = new ParamDef("sz", "Altura máxima", ParamKind.Length, 0.0, 0.0, null, "mm. Solo con «Personalizada»");
			presets = MaterialOptions;
			array[4] = new ParamDef("material", "Material", ParamKind.Text, 0.0, null, null, "Material de esta máquina. «El del proyecto» usa el de la cabecera", "proyecto", presets);
			array[5] = new ParamDef("layer", "Espesor de capa", ParamKind.Number, 40.0, 10.0, 200.0, "µm. Habitual en LPBF: 30–60 µm");
			array[6] = new ParamDef("angle", "Ángulo crítico", ParamKind.Angle, 45.0, 10.0, 89.0, "Desde la placa. Las caras que miran hacia abajo con menos inclinación necesitan soporte. 45° es lo habitual; con buenos parámetros, 30–35°");
			array[7] = new ParamDef("hatch", "Distancia entre pasadas", ParamKind.Length, 0.1, 0.01, 1.0, "mm entre líneas de rayado. Habitual 0,08–0,14 mm");
			array[8] = new ParamDef("contour_offset", "Compensación del haz", ParamKind.Length, 0.05, 0.0, 0.5, "mm que el contorno se mete hacia dentro para compensar el ancho del cordón (la mitad del ancho aproximadamente)");
			array[9] = new ParamDef("v_hatch", "Velocidad de rayado", ParamKind.Number, 1000.0, 10.0, 20000.0, "mm/s. Solo para estimar el tiempo");
			array[10] = new ParamDef("power", "Potencia de rayado", ParamKind.Number, 280.0, 10.0, 5000.0, "W. Para la densidad de energía que da «Corte y rayado»: potencia / (velocidad × distancia entre pasadas × capa)");
			array[11] = new ParamDef("v_contour", "Velocidad de contorno", ParamKind.Number, 600.0, 10.0, 20000.0, "mm/s");
			array[12] = new ParamDef("v_support", "Velocidad de soportes", ParamKind.Number, 1500.0, 10.0, 20000.0, "mm/s");
			array[13] = new ParamDef("recoat", "Tiempo de recubrimiento", ParamKind.Number, 9.0, 0.0, 120.0, "Segundos por capa para extender el polvo");
			array[14] = new ParamDef("lasers", "Láseres", ParamKind.Integer, 1.0, 1.0, 16.0, "El tiempo de exposición se reparte entre ellos");
			array[15] = new ParamDef("eps", "Deformación inherente (plano)", ParamKind.Number, 0.0, 0.0, 50.0, "Contracción de cada capa en el plano XY, en ‰ (por mil). 0 = teórica sin calibrar (−(1−ν)·σy/E). Pon aquí la que te dé el nodo «Calibración»");
			array[16] = new ParamDef("eps_z", "Deformación inherente (Z)", ParamKind.Number, 0.0, -50.0, 50.0, "‰ en la dirección de construcción. Suele ser pequeña: 0 está bien al principio");
			return Lista.De<ParamDef>(array);
		}
	}


    public override IReadOnlyList<PortDef> Outputs => [new("machine", "Máquina", PortTypes.Machine)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		string text = i.T("material");
		bool flag = (((text != null && text.Length == 0) || text == "proyecto") ? true : false);
		Material material = (flag ? Prep.ProjectMaterial(ctx) : Materials.Get(i.T("material")));
		var (num, num2, num3, name) = ((i.T("preset") == "") ? "m250" : i.T("preset")) switch
		{
			"m400" => (400f, 400f, 400f, "Grande 400 × 400 × 400"), 
			"m125" => (125f, 125f, 125f, "Pequeña 125 × 125 × 125"), 
			"m600" => (600f, 600f, 600f, "Muy grande 600 × 600 × 600"), 
			"personal" => ((float)i.P("sx"), (float)i.P("sy"), (float)i.P("sz"), "Personalizada"), 
			_ => (250f, 250f, 325f, "Media 250 × 250 × 325"), 
		};
		if (num <= 0f || num2 <= 0f || num3 <= 0f)
		{
			throw new ArgumentException("Con «Personalizada» indica la placa X, Y y la altura máxima");
		}
		bool flag2 = i.P("eps") > 0.0;
		double num4 = (flag2 ? ((0.0 - i.P("eps")) / 1000.0) : MachineProfile.TheoreticalStrain(material));
		MachineProfile value = new MachineProfile(name, num, num2, num3, material, i.P("layer") / 1000.0, i.P("angle"), i.P("hatch"), i.P("contour_offset"), i.P("v_hatch"), i.P("v_contour"), i.P("v_support"), i.P("recoat"), (int)i.P("lasers"), num4, (0.0 - i.P("eps_z")) / 1000.0, flag2, i.P("power"));
		NodeOutputs nodeOutputs = new NodeOutputs();
		nodeOutputs.Values["machine"] = value;
		nodeOutputs.Metrics["plate_x_mm"] = num;
		nodeOutputs.Metrics["plate_y_mm"] = num2;
		nodeOutputs.Metrics["max_height_mm"] = num3;
		nodeOutputs.Metrics["inherent_strain_permil"] = Math.Round((0.0 - num4) * 1000.0, 3);
		return nodeOutputs;
	}
}


/// <summary>
/// Places parts on the plate: each part (and its copies) is set at the chosen height above the plate and the parts are
/// spread over the plate in rows, or the first one goes where you say. Checks that everything fits the machine.
/// </summary>
public sealed class BuildPlateNode : NodeType
{
    public override string Id => "proc.build";
    public override string Label => "Placa de construcción";
    public override string Category => "Preparación";
    public override string DefaultGroup => "fabricacion";
    public override IReadOnlyList<string> UsesSettings => ["material"];
    public override string Description =>
        "Coloca una o varias piezas en la placa de la máquina, a la altura elegida para dejar sitio a los soportes, y comprueba que caben. Ejemplo: 4 copias de un soporte a 3 mm de la placa, repartidas solas con 8 mm entre piezas.";

    static readonly ParamOption[] Modes = [new("auto", "Repartir solas en filas"), new("manual", "Pieza 1 en la posición indicada")];

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("lift", "Altura sobre la placa", ParamKind.Length, 3, 0, 100,
            Help: "mm entre la placa y la parte más baja de la pieza: ahí van los soportes y el corte de la placa. 0 = apoyada directamente"),
        new("copies", "Copias de la pieza 1", ParamKind.Integer, 1, 1, 200, Help: "Cuántas veces se construye la primera pieza"),
        new("spacing", "Separación entre piezas", ParamKind.Length, 8, 0, 200, Help: "mm mínimos entre piezas vecinas"),
        new("margin", "Margen al borde", ParamKind.Length, 10, 0, 200, Help: "mm libres en el borde de la placa"),
        new("mode", "Colocación", ParamKind.Text, 0, DefaultText: "auto", Options: Modes),
        new("x", "Centro X (pieza 1)", ParamKind.Length, 0, Help: "mm desde la esquina de la placa. Solo en colocación manual; 0 = centro de la placa"),
        new("y", "Centro Y (pieza 1)", ParamKind.Length, 0, Help: "mm. Solo en colocación manual; 0 = centro de la placa"),
    ];

    public override IReadOnlyList<PortDef> Inputs =>
    [
        new("part", "Pieza 1", PortTypes.Part), new("part2", "Pieza 2", PortTypes.Part, Optional: true),
        new("part3", "Pieza 3", PortTypes.Part, Optional: true), new("part4", "Pieza 4", PortTypes.Part, Optional: true),
        new("machine", "Máquina", PortTypes.Machine, Optional: true),
    ];
    public override IReadOnlyList<PortDef> Outputs => [new("build", "Placa", PortTypes.Build)];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var machine = Prep.Machine(ctx, i);
        var lib = Prep.Lib(ctx);
        float lift = (float)i.P("lift"), gap = (float)i.P("spacing"), margin = (float)i.P("margin");
        var sources = new List<Solid>();
        var first = Prep.AsSolid(ctx, i.Port<object>("part"));
        for (int k = 0; k < Math.Max(1, (int)i.P("copies")); k++) sources.Add(first);
        foreach (var p in new[] { "part2", "part3", "part4" })
            if (i.Opt<object>(p) is { } extra) sources.Add(Prep.AsSolid(ctx, extra));

        // footprint rectangles, then rows along X (tallest-first keeps rows even)
        var place = new Vector2[sources.Count];
        if (i.T("mode") == "manual" && sources.Count == 1)
        {
            float cx = i.P("x") > 0 ? (float)i.P("x") : machine.SizeX / 2, cy = i.P("y") > 0 ? (float)i.P("y") : machine.SizeY / 2;
            place[0] = new(cx, cy);
        }
        else
        {
            var order = Enumerable.Range(0, sources.Count).OrderByDescending(k => sources[k].Max.Y - sources[k].Min.Y).ToArray();
            float x = margin, y = margin, rowH = 0, usedW = 0;
            var rows = new List<(int[] items, float width)>();
            var current = new List<int>();
            foreach (var k in order)
            {
                var s = sources[k];
                float w = s.Max.X - s.Min.X, d = s.Max.Y - s.Min.Y;
                if (x > margin && x + w > machine.SizeX - margin) { rows.Add((current.ToArray(), x - gap)); current.Clear(); x = margin; y += rowH + gap; rowH = 0; }
                if (x + w > machine.SizeX - margin || y + d > machine.SizeY - margin)
                    throw new ArgumentException($"No caben todas las piezas en la placa de {machine.SizeX:0} × {machine.SizeY:0} mm (han cabido {k} de {sources.Count}). Reduce copias, separación o margen, o usa una máquina mayor");
                place[k] = new(x + w / 2, y + d / 2);
                current.Add(k);
                x += w + gap; rowH = Math.Max(rowH, d); usedW = Math.Max(usedW, x - gap);
            }
            rows.Add((current.ToArray(), x - gap));
            // centre the whole layout on the plate
            float totalH = y + rowH - margin, offY = (machine.SizeY - 2 * margin - totalH) / 2;
            foreach (var (row, width) in rows)
            {
                float offX = (machine.SizeX - margin - width) / 2;
                foreach (var k in row) place[k] += new Vector2(offX, offY);
            }
        }

        var items = new List<Solid>();
        for (int k = 0; k < sources.Count; k++)
        {
            var s = sources[k];
            var c = (s.Min + s.Max) / 2;
            var d = new Vector3(place[k].X - c.X, place[k].Y - c.Y, lift - s.Min.Z);
            items.Add(Prep.Transformed(lib, s, Matrix4x4.CreateTranslation(d)));
        }
        foreach (var it in items)
        {
            if (it.Max.Z > machine.SizeZ) throw new ArgumentException($"La pieza mide {it.Max.Z:0.#} mm de alto con la elevación y la máquina llega a {machine.SizeZ:0} mm");
            if (it.Min.X < -0.01 || it.Min.Y < -0.01 || it.Max.X > machine.SizeX + 0.01 || it.Max.Y > machine.SizeY + 0.01)
                throw new ArgumentException("La pieza se sale de la placa: revisa la posición");
        }
        var parts = Prep.Union(lib, items);
        var o = new NodeOutputs();
        o.Values["build"] = new BuildPlate { Machine = machine, Items = items, Parts = parts };
        o.Metrics["parts"] = items.Count;
        o.Metrics["volume_mm3"] = Math.Round(parts.VolumeMm3, 1);
        o.Metrics["build_height_mm"] = Math.Round(parts.Max.Z, 2);
        double foot = items.Sum(s => (s.Max.X - s.Min.X) * (s.Max.Y - s.Min.Y));
        o.Metrics["plate_use_pct"] = Math.Round(100 * foot / (machine.SizeX * machine.SizeY), 1);
        return o;
    }
}
