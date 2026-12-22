using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Everest.Geometry;

/// <summary>
/// Triply periodic minimal surfaces as sheets of thickness t. Distance is approximated as |f| / |∇f| with the exact
/// analytic gradient, which is accurate near the surface (where the shell lives). Thickness can grade linearly in Z.
/// </summary>
sealed class Tpms(string type, float cell, float t0, float t1, float z0, float z1) : IImplicit
{
    readonly float _k = 2 * MathF.PI / cell;

    public float fSignedDistance(in Vector3 p)
    {
        float x = _k * p.X, y = _k * p.Y, z = _k * p.Z;
        float sx = MathF.Sin(x), cx = MathF.Cos(x), sy = MathF.Sin(y), cy = MathF.Cos(y), sz = MathF.Sin(z), cz = MathF.Cos(z);
        float f, gx, gy, gz;
        switch (type)
        {
            case "schwarz_p":
                f = cx + cy + cz; gx = -sx; gy = -sy; gz = -sz; break;
            case "diamond":
                f = sx * sy * sz + sx * cy * cz + cx * sy * cz + cx * cy * sz;
                gx = cx * sy * sz + cx * cy * cz - sx * sy * cz - sx * cy * sz;
                gy = sx * cy * sz - sx * sy * cz + cx * cy * cz - cx * sy * sz;
                gz = sx * sy * cz - sx * cy * sz - cx * sy * sz + cx * cy * cz; break;
            case "neovius":
                f = 3 * (cx + cy + cz) + 4 * cx * cy * cz;
                gx = -3 * sx - 4 * sx * cy * cz; gy = -3 * sy - 4 * cx * sy * cz; gz = -3 * sz - 4 * cx * cy * sz; break;
            default: // gyroid
                f = sx * cy + sy * cz + sz * cx;
                gx = cx * cy - sz * sx; gy = -sx * sy + cy * cz; gz = -sy * sz + cz * cx; break;
        }
        float g = MathF.Max(_k * MathF.Sqrt(gx * gx + gy * gy + gz * gz), 1e-3f * _k);
        float u = z1 > z0 ? Math.Clamp((p.Z - z0) / (z1 - z0), 0, 1) : 0;
        float t = t0 + (t1 - t0) * u;
        return MathF.Abs(f) / g - t / 2;
    }

    /// <summary>Signed distance (mm, approximate: f / |∇f|) to the minimal surface of the type, for a cell of size L.</summary>
    public static float Signed(string type, Vector3 p, float cell)
    {
        float k = 2 * MathF.PI / cell;
        float x = k * p.X, y = k * p.Y, z = k * p.Z;
        float sx = MathF.Sin(x), cx = MathF.Cos(x), sy = MathF.Sin(y), cy = MathF.Cos(y), sz = MathF.Sin(z), cz = MathF.Cos(z);
        float f, gx, gy, gz;
        switch (type)
        {
            case "schwarz_p": f = cx + cy + cz; gx = -sx; gy = -sy; gz = -sz; break;
            case "diamond":
                f = sx * sy * sz + sx * cy * cz + cx * sy * cz + cx * cy * sz;
                gx = cx * sy * sz + cx * cy * cz - sx * sy * cz - sx * cy * sz;
                gy = sx * cy * sz - sx * sy * cz + cx * cy * cz - cx * sy * sz;
                gz = sx * sy * cz - sx * cy * sz - cx * sy * sz + cx * cy * cz; break;
            case "neovius":
                f = 3 * (cx + cy + cz) + 4 * cx * cy * cz;
                gx = -3 * sx - 4 * sx * cy * cz; gy = -3 * sy - 4 * cx * sy * cz; gz = -3 * sz - 4 * cx * cy * sz; break;
            default:
                f = sx * cy + sy * cz + sz * cx; gx = cx * cy - sz * sx; gy = -sx * sy + cy * cz; gz = -sy * sz + cz * cx; break;
        }
        float g = MathF.Max(k * MathF.Sqrt(gx * gx + gy * gy + gz * gz), 0.05f * k);
        return f / g;
    }
}

/// <summary>A value from 0 to 1 that follows a direction, the distance to a point, or a results field.</summary>
public sealed class Driver
{
    public static readonly ParamOption[] Options =
    [
        new("fijo", "Fijo (sin variación)"), new("x", "A lo largo de X"), new("y", "A lo largo de Y"), new("z", "A lo largo de Z (altura)"),
        new("radial", "Distancia al centro"), new("campo", "Un campo de resultados (simulación)"),
    ];
    readonly string _mode; readonly float _a, _b; readonly Vector3 _c; readonly SimField? _field; readonly string _name;

    public Driver(string mode, float a, float b, Vector3 center, SimField? field, string fieldName)
    {
        _mode = mode; _c = center; _field = field; _name = fieldName;
        if (mode == "campo")
        {
            if (field is null) throw new ArgumentException("Para variar según un campo, conecta unos resultados (estático, modal o importados) a la entrada «Campo»");
            field.Require(fieldName);
            if (Math.Abs(b - a) < 1e-9)
            {
                // no range given: use the field's own range, ignoring the top 1 % (stress peaks at a few nodes would
                // otherwise squeeze everything else to the low end)
                var v = field.Values(fieldName).OrderBy(x => x).ToArray();
                a = v[0]; b = v[(int)(0.99 * (v.Length - 1))];
                if (b - a < 1e-9) b = a + 1;
            }
        }
        _a = a; _b = b;
    }

    public float At(Vector3 p)
    {
        float x = _mode switch
        {
            "x" => p.X, "y" => p.Y, "z" => p.Z, "radial" => Vector3.Distance(p, _c),
            "campo" => _field!.Sample(_name, p), _ => _a,
        };
        if (_mode == "fijo" || Math.Abs(_b - _a) < 1e-9) return 0;
        float t = Math.Clamp((x - _a) / (_b - _a), 0, 1);
        return t * t * (3 - 2 * t); // smooth start and end of the transition
    }
}

public sealed class GradedLatticeNode : ModifierNode
{

    public override string Id => "lat.graded";

	public override int Version => 2;

    public override string Label => "Lattice graduado";

    public override string Category => "Lattices";

	public override string Description => "Rellena la pieza con un TPMS cuyo espesor de pared (en mm reales) y tamaño de celda cambian de un sitio a otro, siguiendo un eje, la distancia a un punto o un campo de simulación; y que puede pasar de un tipo a otro en una franja donde los dos se unen sin romperse. Comprueba piezas sueltas, paredes finas y polvo atrapado.";

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[24];
			IReadOnlyList<ParamOption> types = TpmsNode.Types;
			array[0] = new ParamDef("type_a", "Tipo al inicio", ParamKind.Text, 0.0, null, null, "Gyroid: isótropo y autoportante. Schwarz P: rígido a compresión. Diamante: el más rígido a igual masa. Neovius: más superficie (calor)", "gyroid", types);
			types = TpmsNode.Types;
			array[1] = new ParamDef("type_b", "Tipo al final", ParamKind.Text, 0.0, null, null, "Igual al inicial = sin cambio de tipo", "gyroid", types);
			types = Driver.Options;
			array[2] = new ParamDef("blend", "Cambio de tipo según", ParamKind.Text, 0.0, null, null, "Qué gobierna el paso de un tipo al otro. En la franja entre «desde» y «hasta» conviven los dos, unidos", "z", types);
			array[3] = new ParamDef("blend_a", "Franja desde", ParamKind.Number, 0.0, null, null, "Valor (mm o del campo) donde empieza la franja de transición");
			array[4] = new ParamDef("blend_b", "Franja hasta", ParamKind.Number, 30.0, null, null, "Donde acaba. Se ensancha sola hasta al menos una celda si es más estrecha");
			types = Driver.Options;
			array[5] = new ParamDef("thick", "Espesor según", ParamKind.Text, 0.0, null, null, "Qué gobierna el espesor de pared. Ejemplo: campo «energia_deformacion» de un estudio: más pared donde más trabaja", "fijo", types);
			array[6] = new ParamDef("t0", "Espesor mínimo", ParamKind.Length, 0.6, 0.05, null, "Espesor real de pared (mm) donde el gobernador vale 0");
			array[7] = new ParamDef("t1", "Espesor máximo", ParamKind.Length, 1.4, 0.05, null, "Espesor real donde vale 1");
			array[8] = new ParamDef("thick_a", "Espesor: desde", ParamKind.Number, 0.0, null, null, "Valor del gobernador para el espesor mínimo (con campo, 0 y 0 = automático)");
			array[9] = new ParamDef("thick_b", "Espesor: hasta", ParamKind.Number, 0.0, null, null, "Valor para el espesor máximo");
			types = Driver.Options;
			array[10] = new ParamDef("cell_by", "Celda según", ParamKind.Text, 0.0, null, null, "Qué gobierna el tamaño de celda. Celdas pequeñas donde hay que repartir carga, grandes donde sobra", "fijo", types);
			array[11] = new ParamDef("cell", "Celda mínima", ParamKind.Length, 8.0, 0.5, null, "Tamaño de celda donde el gobernador vale 0 (o el único, si es fijo)");
			array[12] = new ParamDef("cell1", "Celda máxima", ParamKind.Length, 12.0, 0.5, null, "Tamaño donde el gobernador de celda vale 1");
			array[13] = new ParamDef("cell_a", "Celda: desde", ParamKind.Number, 0.0, null, null, "Valor del gobernador para la celda mínima (con campo, 0 y 0 = automático)");
			array[14] = new ParamDef("cell_b", "Celda: hasta", ParamKind.Number, 0.0, null, null, "Valor para la celda máxima");
			array[15] = new ParamDef("invert_cell", "Celda pequeña donde el campo es alto", ParamKind.Bool, 1.0, null, null, "Sí: más carga (campo alto) = celda más pequeña");
			array[16] = new ParamDef("min_wall", "Pared mínima imprimible", ParamKind.Length, 0.35, 0.05, null, "Nunca se baja de aquí. En LPBF, por debajo de 0,3–0,4 mm la pared no sale fiable");
			array[17] = new ParamDef("skin", "Piel exterior", ParamKind.Length, 0.0, 0.0, null, "Piel maciza alrededor del lattice. 0 = lattice abierto (ojo: con piel, el polvo queda atrapado si no hay salidas)");
			array[18] = new ParamDef("cx", "Centro X", ParamKind.Length, 0.0, null, null, "Centro para las opciones radiales");
			array[19] = new ParamDef("cy", "Centro Y", ParamKind.Length, 0.0);
			array[20] = new ParamDef("cz", "Centro Z", ParamKind.Length, 0.0);
			array[21] = new ParamDef("field_name", "Campo", ParamKind.Text, 0.0, null, null, "Campo cuando algo va «según un campo»: energia_deformacion (combinada de los casos), von_mises, desplazamiento, modo_1_amplitud…", "energia_deformacion");
			array[22] = new ParamDef("checks", "Comprobar para LPBF", ParamKind.Bool, 1.0, null, null, "Piezas sueltas, paredes finas, polvo atrapado y voladizo");
			array[23] = new ParamDef("drop_loose", "Quitar piezas sueltas", ParamKind.Bool, 1.0, null, null, "Las islas que quedan sueltas al recortar el lattice con la pieza se quitan (en la máquina flotarían en el polvo)");
			return Lista.De<ParamDef>(array);
		}
	}

    public override IReadOnlyList<PortDef> Inputs =>
        [new("in", "Sólido", SolidType), new("field", "Campo", PortTypes.Field, Optional: true)];

	public override IReadOnlyList<PortDef> Outputs => Lista.De<PortDef>(new PortDef[4]
	{
		new PortDef("out", "Lattice", "solid"),
		new PortDef("avisos", "Zonas con aviso", "solid"),
		new PortDef("campos", "Espesor y celda", "field"),
		new PortDef("material", "Material equivalente", "material")
	});

	public static IGradedEvaluator? Gpu { get; set; }

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		SimField simField = i.Opt<SimField>("field");
		Vector3 center = new Vector3((float)i.P("cx"), (float)i.P("cy"), (float)i.P("cz"));
		string fieldName = i.T("field_name");
		string text = i.T("type_a");
		string text2 = i.T("type_b");
		float t0 = (float)i.P("t0");
		float t1 = (float)i.P("t1");
		float c0 = (float)i.P("cell");
		float c1 = (float)i.P("cell1");
		float minWall = (float)i.P("min_wall");
		float num = (float)i.P("skin");
		Driver thick = new Driver(i.T("thick"), (float)i.P("thick_a"), (float)i.P("thick_b"), center, (i.T("thick") == "campo") ? simField : null, fieldName);
		bool flag = i.T("cell_by") != "fijo" && (double)Math.Abs(c1 - c0) > 0.0001;
		Driver cellD = new Driver(i.T("cell_by"), (float)i.P("cell_a"), (float)i.P("cell_b"), center, (i.T("cell_by") == "campo") ? simField : null, fieldName);
		bool invert = i.P("invert_cell") >= 0.5 && i.T("cell_by") == "campo";
		float num2 = (float)i.P("blend_a");
		float num3 = (float)i.P("blend_b");
		float num4 = (flag ? MathF.Max(c0, c1) : c0);
		bool flag2 = false;
		bool flag3 = text != text2;
		string key;
		if (flag3)
		{
			key = i.T("blend");
			bool flag4;
			switch (key)
			{
			case "x":
			case "y":
			case "z":
			case "radial":
				flag4 = true;
				break;
			default:
				flag4 = false;
				break;
			}
			flag3 = flag4;
		}
		if (flag3 && MathF.Abs(num3 - num2) < num4)
		{
			float num5 = (num2 + num3) / 2f;
			float num6 = ((num3 >= num2) ? 1 : (-1));
			num2 = num5 - num6 * num4 / 2f;
			num3 = num5 + num6 * num4 / 2f;
			flag2 = true;
		}
		Driver blend = new Driver(i.T("blend"), num2, num3, center, (i.T("blend") == "campo") ? simField : null, fieldName);
		GradedField gradedField = new GradedField(solid.Min, solid.Max, (Vector3 p) =>
		{
			float num7 = cellD.At(p);
			if (invert)
			{
				num7 = 1f - num7;
			}
			return c0 + (c1 - c0) * num7;
		}, (Vector3 p) => t0 + (t1 - t0) * thick.At(p), (Vector3 p) => blend.At(p), text, text2, minWall, flag);
		string text3 = "CPU";
		IGradedEvaluator gpu = Gpu;
		Voxels v;
		if (gpu != null && gpu.TryIntersect(solid.Voxels, gradedField, out Voxels lattice, out string device))
		{
			v = lattice;
			text3 = device;
		}
		else
		{
			v = ParallelImplicit.Intersect(solid.Voxels, gradedField.Sheet);
		}
		Voxels voxels = null;
		if (num > 0f)
		{
			using Voxels o = solid.Voxels.PkOffset(0f - num);
			voxels = solid.Voxels.PkSubtract(o);
			v.PkAdd(voxels);
		}
		NodeOutputs nodeOutputs = SolidNode.Result(v);
		Solid solid2 = (Solid)nodeOutputs.Values["out"];
		nodeOutputs.Metrics["volume_fraction_pct"] = Math.Round(100.0 * solid2.VolumeMm3 / solid.VolumeMm3, 2);
		nodeOutputs.Metrics["gpu"] = ((!(text3 == "CPU")) ? 1 : 0);
		if (flag2)
		{
			nodeOutputs.Metrics["band_widened_mm"] = Math.Round(num4, 2);
		}
		var (value, value2, value3, value4, value5, value6) = Fields(ctx, solid, gradedField, text, text2, voxels);
		voxels?.Dispose();
		nodeOutputs.Values["campos"] = value;
		nodeOutputs.Values["material"] = value2;
		nodeOutputs.Metrics["wall_min_mm"] = Math.Round(value3, 3);
		nodeOutputs.Metrics["wall_max_mm"] = Math.Round(value4, 3);
		nodeOutputs.Metrics["cell_min_mm"] = Math.Round(value5, 2);
		nodeOutputs.Metrics["cell_max_mm"] = Math.Round(value6, 2);
		if (i.P("checks") >= 0.5)
		{
			bool flag5 = i.P("drop_loose") >= 0.5;
			LatticeChecks.Result result = LatticeChecks.Run(solid2.Voxels, solid, minWall, flag5);
			double value7;
			if (flag5)
			{
				Voxels loose = result.Loose;
				if (loose != null)
				{
					Voxels v2 = solid2.Voxels.PkSubtract(loose);
					loose.Dispose();
					nodeOutputs.Metrics["loose_removed"] = result.Metrics["loose_pieces"];
					nodeOutputs.Metrics["loose_removed_mm3"] = result.Metrics["loose_volume_mm3"];
					result.Metrics["loose_pieces"] = 0.0;
					result.Metrics["loose_volume_mm3"] = 0.0;
					NodeOutputs nodeOutputs2 = SolidNode.Result(v2);
					nodeOutputs.Values["out"] = nodeOutputs2.Values["out"];
					foreach (KeyValuePair<string, double> metric in nodeOutputs2.Metrics)
					{
						metric.Deconstruct(out key, out value7);
						string key2 = key;
						double value8 = value7;
						nodeOutputs.Metrics[key2] = value8;
					}
					nodeOutputs.Metrics["volume_fraction_pct"] = Math.Round(100.0 * ((Solid)nodeOutputs.Values["out"]).VolumeMm3 / solid.VolumeMm3, 2);
				}
			}
			foreach (KeyValuePair<string, double> metric2 in result.Metrics)
			{
				metric2.Deconstruct(out key, out value7);
				string key3 = key;
				double value9 = value7;
				nodeOutputs.Metrics[key3] = value9;
			}
			nodeOutputs.Values["avisos"] = new Solid(result.Marks);
		}
		else
		{
			nodeOutputs.Values["avisos"] = new Solid(new Voxels(solid2.Voxels.lib));
		}
		return nodeOutputs;
	}

	private static (SimField campos, LatticeMaterial mat, double tMin, double tMax, double cMin, double cMax) Fields(EvalContext ctx, Solid s, GradedField gf, string ta, string tb, Voxels? shell)
	{
		using (Trace.Lib("EVEREST", "lattice: campos de espesor y celda, material equivalente"))
		{
			GeometryKernel geometryKernel = ctx.KernelAs<GeometryKernel>();
			using Mesh mesh = s.Voxels.PkMesh();
			int num = mesh.nVertexCount();
			int num2 = mesh.nTriangleCount();
			Vector3[] pts = new Vector3[num];
			for (int i = 0; i < num; i++)
			{
				pts[i] = mesh.vecVertexAt(i);
			}
			int[] array = new int[num2 * 3];
			for (int j = 0; j < num2; j++)
			{
				Triangle triangle = mesh.oTriangleAt(j);
				array[3 * j] = triangle.A;
				array[3 * j + 1] = triangle.B;
				array[3 * j + 2] = triangle.C;
			}
			float[] th = new float[num];
			float[] ce = new float[num];
			float[] rho = new float[num];
			float[] stiff = new float[num];
			double num3 = double.MaxValue;
			double num4 = 0.0;
			double num5 = double.MaxValue;
			double num6 = 0.0;
			Parallel.For(0, num, (int k) =>
			{
				Span<float> o = stackalloc float[15];
				gf.Sample(pts[k], o);
				float num8 = MathF.Max(o[12], gf.MinWall);
				float num9 = o[14];
				float num10 = o[13];
				th[k] = num8;
				ce[k] = num9;
				string type = ((num10 < 0.5f) ? ta : tb);
				double num11 = LatticeTable.Density(type, num8 / num9);
				rho[k] = (float)num11;
				stiff[k] = (float)LatticeTable.Stiffness(type, num11);
			});
			for (int num7 = 0; num7 < num; num7++)
			{
				num3 = Math.Min(num3, th[num7]);
				num4 = Math.Max(num4, th[num7]);
				num5 = Math.Min(num5, ce[num7]);
				num6 = Math.Max(num6, ce[num7]);
			}
			string path = geometryKernel.NewWorkFile("resultados", ".evf");
			EvfWriter.Write(path, pts, array, new Dictionary<string, float[]>
			{
				["espesor_mm"] = th,
				["celda_mm"] = ce,
				["densidad_relativa"] = rho,
				["rigidez_relativa"] = stiff
			});
			float[] grid = new float[gf.Nx * gf.Ny * gf.Nz];
			Parallel.For(0, gf.Nz, (int z) =>
			{
				Span<float> span = stackalloc float[15];
				for (int k = 0; k < gf.Ny; k++)
				{
					for (int l = 0; l < gf.Nx; l++)
					{
						int num8 = (z * gf.Ny + k) * gf.Nx + l;
						_ = gf.Origin + new Vector3(l, k, z) * gf.H;
						for (int m = 0; m < 15; m++)
						{
							span[m] = gf.Data[num8 * 15 + m];
						}
						float num9 = MathF.Max(span[12], gf.MinWall);
						float num10 = span[14];
						string type = ((span[13] < 0.5f) ? ta : tb);
						double rho2 = LatticeTable.Density(type, num9 / num10);
						grid[num8] = (float)LatticeTable.Stiffness(type, rho2);
					}
				}
			});
			if (shell != null)
			{
				Parallel.For(0, gf.Nz, (int z) =>
				{
					for (int k = 0; k < gf.Ny; k++)
					{
						for (int l = 0; l < gf.Nx; l++)
						{
							if (shell.bIsInside(gf.Origin + new Vector3(l, k, z) * gf.H))
							{
								grid[(z * gf.Ny + k) * gf.Nx + l] = 1f;
							}
						}
					}
				});
			}
			string path2 = geometryKernel.NewWorkFile("material", ".npy");
			Npy.WriteF4(path2, grid, gf.Nz, gf.Ny, gf.Nx);
			return (campos: new SimField(path), mat: new LatticeMaterial(path2, gf.Origin - new Vector3(gf.H / 2f), gf.H), tMin: num3, tMax: num4, cMin: num5, cMax: num6);
		}
	}
}


public sealed class TpmsNode : ModifierNode
{
    public override string Id => "geo.tpms";
    public override string Label => "Lattice TPMS";
    public override string Category => "Lattices";
    public override string Description => "Rellena el sólido de entrada con una superficie mínima periódica (lámina). El espesor puede variar de abajo a arriba.";
    public static readonly ParamOption[] Types =
    [
        new("gyroid", "Gyroid"), new("schwarz_p", "Schwarz P"), new("diamond", "Diamante (Schwarz D)"), new("neovius", "Neovius"),
    ];
    public override IReadOnlyList<ParamDef> Params =>
    [
        new("type", "Tipo", ParamKind.Text, 0, DefaultText: "gyroid", Options: Types),
        new("cell", "Tamaño de celda", ParamKind.Length, 8, 0.5),
        new("t0", "Espesor abajo", ParamKind.Length, 0.8, 0.05),
        new("t1", "Espesor arriba", ParamKind.Length, 0.8, 0.05),
    ];
    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var s = i.Port<Solid>("in");
        var tpms = new Tpms(i.T("type"), (float)i.P("cell"), (float)i.P("t0"), (float)i.P("t1"), s.Min.Z, s.Max.Z);
        return Result(ParallelImplicit.Intersect(s.Voxels, p => tpms.fSignedDistance(p)));
    }
}

public sealed class StrutLatticeNode : ModifierNode
{
	public static readonly ParamOption[] Types = new ParamOption[4]
	{
		new ParamOption("cubic", "Cúbica"),
		new ParamOption("bcc", "BCC"),
		new ParamOption("fcc", "FCC"),
		new ParamOption("octet", "Octet")
	};

    public override string Id => "geo.strut_lattice";

    public override string Label => "Lattice de barras";

    public override string Category => "Lattices";

    public override string Description => "Rellena el sólido de entrada con una red de barras (cúbica, BCC, FCC u octet).";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("type", "Tipo", ParamKind.Text, 0, DefaultText: "bcc", Options: Types),
        new("cell", "Tamaño de celda", ParamKind.Length, 8, 0.5),
        new("d", "Diámetro de barra", ParamKind.Length, 1, 0.05),
    ];


    /// <summary>Beams of one unit cell, in cell coordinates. Neighbouring cells complete the shared edges.</summary>
    static IEnumerable<(Vector3, Vector3)> Cell(string type)
    {
        Vector3 V(float a, float b, float c) => new(a, b, c);
        if (type is "cubic") { yield return (V(0, 0, 0), V(1, 0, 0)); yield return (V(0, 0, 0), V(0, 1, 0)); yield return (V(0, 0, 0), V(0, 0, 1)); }
        if (type is "bcc")
            for (int a = 0; a < 2; a++) for (int b = 0; b < 2; b++) for (int c = 0; c < 2; c++) yield return (V(.5f, .5f, .5f), V(a, b, c));
        if (type is "fcc" or "octet")
        {
            yield return (V(0, 0, 0), V(1, 1, 0)); yield return (V(1, 0, 0), V(0, 1, 0));
            yield return (V(0, 0, 0), V(1, 0, 1)); yield return (V(1, 0, 0), V(0, 0, 1));
            yield return (V(0, 0, 0), V(0, 1, 1)); yield return (V(0, 1, 0), V(0, 0, 1));
        }
        if (type is "octet")
        {
            Vector3[] f = [V(.5f, .5f, 0), V(.5f, .5f, 1), V(.5f, 0, .5f), V(.5f, 1, .5f), V(0, .5f, .5f), V(1, .5f, .5f)];
            for (int a = 0; a < 6; a++) for (int b = a + 1; b < 6; b++)
                if (Vector3.Distance(f[a], f[b]) < 0.8f) yield return (f[a], f[b]); // the 12 octahedron edges
        }
    }

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		float num = (float)i.P("cell");
		float num2 = (float)i.P("d") / 2f;
		List<(Vector3, Vector3)> list = Cell(i.T("type")).ToList();
		Vector3 vector = Vector3.Max(Vector3.Zero, (solid.Max - solid.Min) / num) + Vector3.One;
		double num3 = Math.Ceiling(vector.X) * Math.Ceiling(vector.Y) * Math.Ceiling(vector.Z) * (double)list.Count;
		if (num3 > 400000.0)
		{
			throw new ArgumentException($"Demasiadas barras ({num3:0}): aumenta el tamaño de celda");
		}
		Library libSet = SolidNode.Lib(ctx);
		using Lattice lattice = new Lattice(libSet);
		for (int j = 0; j <= (int)vector.X; j++)
		{
			for (int k = 0; k <= (int)vector.Y; k++)
			{
				for (int l = 0; l <= (int)vector.Z; l++)
				{
					Vector3 vector2 = solid.Min + new Vector3(j, k, l) * num;
					foreach (var (vector3, vector4) in list)
					{
						lattice.AddBeam(vector2 + vector3 * num, vector2 + vector4 * num, num2, num2);
					}
				}
			}
		}
		using Voxels v = new Voxels(libSet);
		v.PkRenderLattice(lattice);
		return SolidNode.Result(v.PkIntersect(solid.Voxels));
	}
}


public sealed class InfillNode : ModifierNode
{

    public override string Id => "geo.infill";

    public override string Label => "Piel y relleno lattice";

    public override string Category => "Lattices";

    public override string Description => "Aligera el sólido: deja una piel exterior del espesor dado y rellena el interior con un TPMS.";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("skin", "Espesor de piel", ParamKind.Length, 1.5, 0.05),
        new("type", "Tipo de relleno", ParamKind.Text, 0, DefaultText: "gyroid", Options: TpmsNode.Types),
        new("cell", "Tamaño de celda", ParamKind.Length, 8, 0.5),
        new("t", "Espesor del relleno", ParamKind.Length, 0.8, 0.05),
    ];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Solid solid = i.Port<Solid>("in");
		using Voxels voxels = solid.Voxels.PkOffset(0f - (float)i.P("skin"));
		Voxels v = solid.Voxels.PkSubtract(voxels);
		if (!voxels.bIsEmpty())
		{
			float num = (float)i.P("t");
			Tpms tp = new Tpms(i.T("type"), (float)i.P("cell"), num, num, solid.Min.Z, solid.Max.Z);
			using Voxels o = ParallelImplicit.Intersect(voxels, (Vector3 p) => tp.fSignedDistance(in p));
			v.PkAdd(o);
		}
		return SolidNode.Result(v);
	}
}

