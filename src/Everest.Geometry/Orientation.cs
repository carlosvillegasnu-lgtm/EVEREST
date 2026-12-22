using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Everest.Geometry;

/// <summary>
/// Chooses the build direction: every candidate "up" direction (a dense set over the sphere, then refined around the
/// best) is scored on the part's surface mesh by the support it would need (area facing down flatter than the critical
/// angle, times its height over the plate), the area itself and the build height. The weights say what matters more.
/// </summary>
public static class Orienter
{

    public sealed record Score(Vector3 Up, double SupportVolume, double OverhangArea, double Height);


    public static (Vector3[] c, Vector3[] n, float[] area) Triangles(Mesh m)
    {
        int nt = m.nTriangleCount();
        var c = new Vector3[nt]; var n = new Vector3[nt]; var a = new float[nt];
        for (int i = 0; i < nt; i++)
        {
            m.GetTriangle(i, out var p, out var q, out var r);
            var x = Vector3.Cross(q - p, r - p);
            float len = x.Length();
            c[i] = (p + q + r) / 3; a[i] = len / 2; n[i] = len > 0 ? x / len : Vector3.Zero;
        }
        return (c, n, a);
    }


    public static Score Evaluate(Vector3 up, Vector3[] c, Vector3[] n, float[] a, Vector3[] verts, double cosLimit)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var v in verts) { float h = Vector3.Dot(v, up); if (h < lo) lo = h; if (h > hi) hi = h; }
        float tol = Math.Max((hi - lo) * 0.004f, 0.15f);
        double sv = 0, area = 0;
        for (int i = 0; i < c.Length; i++)
        {
            double down = -Vector3.Dot(n[i], up);
            if (down <= cosLimit) continue;
            float h = Vector3.Dot(c[i], up) - lo;
            if (h <= tol) continue; // on the plate
            area += a[i];
            sv += a[i] * down * h;
        }
        return new Score(up, sv, area, hi - lo);
    }


    public static Vector3[] Sphere(int n)
    {
        var d = new Vector3[n];
        double g = Math.PI * (3 - Math.Sqrt(5));
        for (int i = 0; i < n; i++)
        {
            double z = 1 - 2 * (i + 0.5) / n, r = Math.Sqrt(1 - z * z), t = g * i;
            d[i] = new((float)(r * Math.Cos(t)), (float)(r * Math.Sin(t)), (float)z);
        }
        return d;
    }

	public static (Score best, Score current) Search(Mesh m, double angleDeg, double wSupport, double wArea, double wHeight)
	{
		double maxS;
		double maxA;
		double maxH;
		using (Trace.Lib("EVEREST", $"orientación: buscar entre candidatas en paralelo ({Environment.ProcessorCount} hilos)"))
		{
			(Vector3[], Vector3[], float[]) tuple = Triangles(m);
			Vector3[] c = tuple.Item1;
			Vector3[] n = tuple.Item2;
			float[] a = tuple.Item3;
			Vector3[] verts = new Vector3[m.nVertexCount()];
			for (int i = 0; i < verts.Length; i++)
			{
				verts[i] = m.vecVertexAt(i);
			}
			double cosLimit = Math.Cos(angleDeg * Math.PI / 180.0);
			List<Vector3> cands = Sphere(600).Concat(Lista.De<Vector3>(new Vector3[6]
			{
				Vector3.UnitZ,
				-Vector3.UnitZ,
				Vector3.UnitX,
				-Vector3.UnitX,
				Vector3.UnitY,
				-Vector3.UnitY
			})).ToList();
			Vector3[] bins = Sphere(2000);
			double[] binArea = new double[bins.Length];
			Vector3[] binNormal = new Vector3[bins.Length];
			object gate = new object();
			Parallel.For(0, c.Length, () => (new double[bins.Length], new Vector3[bins.Length]), (int k, ParallelLoopState _, (double[], Vector3[]) acc) =>
			{
				if (n[k] == Vector3.Zero)
				{
					return acc;
				}
				int num5 = 0;
				float num6 = -2f;
				for (int j = 0; j < bins.Length; j++)
				{
					float num7 = Vector3.Dot(n[k], bins[j]);
					if (num7 > num6)
					{
						num6 = num7;
						num5 = j;
					}
				}
				acc.Item1[num5] += a[k];
				acc.Item2[num5] += a[k] * n[k];
				return acc;
			}, ((double[], Vector3[]) acc) =>
			{
				lock (gate)
				{
					for (int j = 0; j < bins.Length; j++)
					{
						binArea[j] += acc.Item1[j];
						binNormal[j] += acc.Item2[j];
					}
				}
			});
			foreach (int item4 in (from b in Enumerable.Range(0, bins.Length)
				orderby binArea[b] descending
				select b).Take(40))
			{
				if (binNormal[item4].LengthSquared() > 0f)
				{
					cands.Add(-Vector3.Normalize(binNormal[item4]));
				}
			}
			Score[] scores = new Score[cands.Count];
			Parallel.For(0, cands.Count, (int k) =>
			{
				scores[k] = Evaluate(cands[k], c, n, a, verts, cosLimit);
			});
			Score item = Evaluate(Vector3.UnitZ, c, n, a, verts, cosLimit);
			maxS = Math.Max(scores.Max((Score s) => s.SupportVolume), 1E-09);
			maxA = Math.Max(scores.Max((Score s) => s.OverhangArea), 1E-09);
			maxH = Math.Max(scores.Max((Score s) => s.Height), 1E-09);
			Score score = scores.MinBy(Cost);
			foreach (Score item5 in scores.OrderBy(Cost).Take(4))
			{
				Score score2 = item5;
				for (double num = 4.0; num > 0.4; num /= 2.0)
				{
					EvalCancel.Check();
					List<Vector3> list = new List<Vector3>();
					(Vector3, Vector3) tuple2 = Basis(score2.Up);
					Vector3 item2 = tuple2.Item1;
					Vector3 item3 = tuple2.Item2;
					for (int num2 = 0; num2 < 12; num2++)
					{
						double num3 = (double)num2 * Math.PI / 6.0;
						double a2 = num * Math.PI / 180.0;
						list.Add(Vector3.Normalize(score2.Up + (float)Math.Tan(a2) * ((float)Math.Cos(num3) * item2 + (float)Math.Sin(num3) * item3)));
					}
					Score score3 = (from d in list.AsParallel()
						select Evaluate(d, c, n, a, verts, cosLimit)).MinBy(Cost);
					if (Cost(score3) < Cost(score2))
					{
						score2 = score3;
					}
				}
				if (Cost(score2) < Cost(score))
				{
					score = score2;
				}
			}
			Vector3[] array = new Vector3[6]
			{
				Vector3.UnitZ,
				-Vector3.UnitZ,
				Vector3.UnitX,
				-Vector3.UnitX,
				Vector3.UnitY,
				-Vector3.UnitY
			};
			foreach (Vector3 vector in array)
			{
				Score score4 = Evaluate(vector, c, n, a, verts, cosLimit);
				if (Cost(score4) <= Cost(score) * 1.01 + 1E-09 && (double)Vector3.Dot(vector, score.Up) > 0.98)
				{
					score = score4;
				}
			}
			return (best: score, current: item);
		}
		double Cost(Score s)
		{
			return wSupport * s.SupportVolume / maxS + wArea * s.OverhangArea / maxA + wHeight * s.Height / maxH;
		}
	}


    static (Vector3, Vector3) Basis(Vector3 d)
    {
        var u = Vector3.Normalize(Vector3.Cross(d, MathF.Abs(d.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY));
        return (u, Vector3.Cross(d, u));
    }


    /// <summary>Rotation (row vectors, as System.Numerics) that turns <paramref name="up"/> into +Z.</summary>
    public static Matrix4x4 ToZ(Vector3 up)
    {
        float d = Math.Clamp(Vector3.Dot(up, Vector3.UnitZ), -1, 1);
        if (d > 0.999999f) return Matrix4x4.Identity;
        if (d < -0.999999f) return Matrix4x4.CreateRotationX(MathF.PI);
        var axis = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        return Matrix4x4.CreateFromAxisAngle(axis, MathF.Acos(d));
    }


    /// <summary>Angles (degrees) of «Transformar» (X, then Y, then Z) that give this rotation.</summary>
    public static (double rx, double ry, double rz) Euler(Matrix4x4 m)
    {
        double sb = -m.M13;
        double rx, ry, rz;
        if (Math.Abs(sb) < 0.99999)
        {
            ry = Math.Asin(sb); rx = Math.Atan2(m.M23, m.M33); rz = Math.Atan2(m.M12, m.M11);
        }
        else
        {
            ry = Math.Sign(sb) * Math.PI / 2; rz = 0;
            rx = sb > 0 ? Math.Atan2(m.M21, m.M31) : Math.Atan2(-m.M21, -m.M31);
        }
        double D(double r) => Math.Round(r * 180 / Math.PI, 2) + 0.0;
        return (D(rx), D(ry), D(rz));
    }
}


public sealed class OrientNode : NodeType
{
    public override string Id => "proc.orient";
    public override string Label => "Orientar";
    public override string Category => "Preparación";
    public override string DefaultGroup => "fabricacion";
    public override string Description =>
        "Gira la pieza para construirla con menos soporte, menos área en voladizo o menos altura, según los pesos que elijas. Prueba cientos de direcciones y afina alrededor de la mejor. Si la pieza es un STEP exacto, sigue siéndolo. Ejemplo: peso 1 al soporte y 0,3 a la altura para un soporte de motor.";

    static readonly ParamOption[] Modes = [new("auto", "Automática"), new("manual", "Manual (ángulos)")];

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("mode", "Modo", ParamKind.Text, 0, DefaultText: "auto", Options: Modes),
        new("angle", "Ángulo crítico", ParamKind.Angle, 0, 0, 89, Help: "0 = el de la máquina (o 45° sin máquina)"),
        new("w_support", "Peso: volumen de soporte", ParamKind.Number, 1, 0, 10, Help: "Cuánto importa gastar poco soporte (y tiempo de limpieza)"),
        new("w_area", "Peso: área en voladizo", ParamKind.Number, 0.3, 0, 10, Help: "Cuánto importa la superficie que queda con mal acabado (la que mira abajo)"),
        new("w_height", "Peso: altura", ParamKind.Number, 0.3, 0, 10, Help: "Cuánto importa construir bajo (menos capas, menos tiempo)"),
        new("rz", "Giro en planta", ParamKind.Angle, 0, -360, 360, Help: "Giro extra alrededor de Z tras orientar, para alinear con la placa o la rasqueta"),
        new("mx", "Manual: giro X", ParamKind.Angle, 0, -360, 360, Help: "Solo en modo manual (orden X, Y, Z, como «Transformar»)"),
        new("my", "Manual: giro Y", ParamKind.Angle, 0, -360, 360),
        new("mz", "Manual: giro Z", ParamKind.Angle, 0, -360, 360),
    ];

    public override IReadOnlyList<PortDef> Inputs => [new("part", "Pieza", PortTypes.Part), new("machine", "Máquina", PortTypes.Machine, Optional: true)];
    public override IReadOnlyList<PortDef> Outputs => [new("out", "Pieza orientada", PortTypes.Part)];

    public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
    {
        var part = i.Port<object>("part");
        var lib = Prep.Lib(ctx);
        double angle = i.P("angle") > 0 ? i.P("angle") : i.Opt<MachineProfile>("machine")?.CritAngleDeg ?? 45;
        using var mesh = part switch
        {
            BrepShape b => MeshOfSurface(lib, b.Surface),
            Solid s => Prep.MeshOf(lib, s),
            _ => throw new ArgumentException("Se esperaba una pieza"),
        };
        Matrix4x4 rot;
        Orienter.Score best, current;
        if (i.T("mode") == "manual")
        {
            rot = MeshOps.Rotation(i.P("mx"), i.P("my"), i.P("mz"));
            Matrix4x4.Invert(rot, out var inv);
            var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, inv)); // the original direction that ends up as +Z
            var (c, n, a) = Orienter.Triangles(mesh);
            var verts = Enumerable.Range(0, mesh.nVertexCount()).Select(mesh.vecVertexAt).ToArray();
            double cl = Math.Cos(angle * Math.PI / 180);
            best = Orienter.Evaluate(up, c, n, a, verts, cl);
            current = Orienter.Evaluate(Vector3.UnitZ, c, n, a, verts, cl);
        }
        else
        {
            (best, current) = Orienter.Search(mesh, angle, i.P("w_support"), i.P("w_area"), i.P("w_height"));
            rot = Orienter.ToZ(best.Up);
        }
        rot *= Matrix4x4.CreateRotationZ((float)(i.P("rz") * Math.PI / 180));
        // rotate about the part's centre and keep its lowest point where it was
        var (min, max) = part is BrepShape bb ? (bb.Min, bb.Max) : (((Solid)part).Min, ((Solid)part).Max);
        var center = (min + max) / 2;
        var m = Matrix4x4.CreateTranslation(-center) * rot * Matrix4x4.CreateTranslation(center);
        var o = new NodeOutputs();
        if (part is BrepShape brep)
        {
            var path = ctx.KernelAs<GeometryKernel>().NewWorkFile("brep", ".brep");
            var r = Engine.Shared.Call("brep.transform", new Dictionary<string, object>
            {
                ["shape"] = brep.Path, ["out"] = path,
                ["m"] = new[] { m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43 },
            });
            var shape = new BrepShape(r);
            o.Values["out"] = shape;
            o.Metrics["volume_mm3"] = Math.Round(shape.VolumeMm3, 1);
        }
        else
        {
            var s = Prep.Transformed(lib, (Solid)part, m);
            o.Values["out"] = s;
            o.Metrics["volume_mm3"] = Math.Round(s.VolumeMm3, 1);
        }
        var (rx, ry, rz) = Orienter.Euler(rot);
        o.Metrics["rot_x_deg"] = rx; o.Metrics["rot_y_deg"] = ry; o.Metrics["rot_z_deg"] = rz;
        o.Metrics["tilt_deg"] = Math.Round(Math.Acos(Math.Clamp(best.Up.Z, -1, 1)) * 180 / Math.PI, 1);
        o.Metrics["support_estimate_mm3"] = Math.Round(best.SupportVolume, 0);
        o.Metrics["support_estimate_before_mm3"] = Math.Round(current.SupportVolume, 0);
        o.Metrics["overhang_area_mm2"] = Math.Round(best.OverhangArea, 1);
        o.Metrics["build_height_mm"] = Math.Round(best.Height, 2);
        return o;
    }

    static Mesh MeshOfSurface(Library lib, TriSurface s)
    {
        var m = new Mesh(lib);
        for (int k = 0; k < s.A.Length; k++) m.nAddTriangle(s.A[k], s.B[k], s.C[k]);
        return m;
    }
}
