using Everest.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;

namespace Everest.Geometry;

/// <summary>Contours of a sampled field at an iso value, as closed polylines with the inside (value below iso) on the left:
/// outer boundaries counter-clockwise, holes clockwise, which is what the CLI format expects.</summary>
public static class MarchingSquares
{
	public static List<float[]> Contours(float[] v, int nx, int ny, float iso, float x0, float y0, float h)
	{
		int W = nx + 2;
		Dictionary<long, long> next = new Dictionary<long, long>();
		Dictionary<long, Vector2> point = new Dictionary<long, Vector2>();
		(long id, int i0, int j0, int i1, int j1)[] edges = new (long, int, int, int, int)[4];
		for (int i = -1; i < ny; i++)
		{
			for (int j = -1; j < nx; j++)
			{
				float num = V(j, i);
				float num2 = V(j + 1, i);
				float num3 = V(j + 1, i + 1);
				float num4 = V(j, i + 1);
				bool flag = num < 0f;
				bool flag2 = num2 < 0f;
				bool flag3 = num3 < 0f;
				bool flag4 = num4 < 0f;
				if (flag == flag2 && flag2 == flag3 && flag3 == flag4)
				{
					continue;
				}
				edges[0] = (id: Hor(j, i), i0: j, j0: i, i1: j + 1, j1: i);
				edges[1] = (id: Ver(j + 1, i), i0: j + 1, j0: i, i1: j + 1, j1: i + 1);
				edges[2] = (id: Hor(j, i + 1), i0: j + 1, j0: i + 1, i1: j, j1: i + 1);
				edges[3] = (id: Ver(j, i), i0: j, j0: i + 1, i1: j, j1: i);
				InlineArray4<bool> buffer = default;
				buffer[0] = flag;
				buffer[1] = flag2;
				buffer[2] = flag3;
				buffer[3] = flag4;
				Span<bool> span = buffer;
				Span<int> span2 = stackalloc int[2];
				Span<int> span3 = stackalloc int[2];
				int num5 = 0;
				int num6 = 0;
				for (int k = 0; k < 4; k++)
				{
					bool flag5 = span[k];
					bool flag6 = span[(k + 1) & 3];
					if (flag5 && !flag6)
					{
						span2[num5++] = k;
					}
					else if (!flag5 & flag6)
					{
						span3[num6++] = k;
					}
				}
				if (num5 == 1)
				{
					Link(span2[0], span3[0]);
					continue;
				}
				bool flag7 = (num + num2 + num3 + num4) / 4f < 0f;
				for (int l = 0; l < 2; l++)
				{
					int num7 = span2[l];
					int to = -1;
					for (int m = 1; m <= 3; m++)
					{
						int num8 = (flag7 ? ((num7 + m) & 3) : ((num7 - m + 4) & 3));
						if (span3[0] == num8 || span3[1] == num8)
						{
							to = num8;
							break;
						}
					}
					Link(num7, to);
				}
			}
		}
		List<float[]> list = new List<float[]>();
		HashSet<long> hashSet = new HashSet<long>();
		foreach (long key2 in next.Keys)
		{
			if (hashSet.Contains(key2))
			{
				continue;
			}
			List<float> list2 = new List<float>();
			long value = key2;
			while (hashSet.Add(value))
			{
				Vector2 vector = point[value];
				list2.Add(vector.X);
				list2.Add(vector.Y);
				if (!next.TryGetValue(value, out value))
				{
					break;
				}
			}
			if (list2.Count >= 6)
			{
				list2.Add(list2[0]);
				list2.Add(list2[1]);
				list.Add(list2.ToArray());
			}
		}
		return list;
		long Hor(int num10, int num9)
		{
			return ((long)(num9 + 1) * (long)W + (num10 + 1)) * 2;
		}
		void Link(int from, int num9)
		{
			var (key, i2, j2, i3, j3) = edges[from];
			var (num10, i4, j4, i5, j5) = edges[num9];
			point[key] = P(i2, j2, i3, j3);
			point[num10] = P(i4, j4, i5, j5);
			next[key] = num10;
		}
		Vector2 P(int num10, int num11, int num13, int num14)
		{
			float num9 = V(num10, num11);
			float num12 = V(num13, num14);
			float num15 = ((Math.Abs(num12 - num9) < 1E-12f) ? 0.5f : (num9 / (num9 - num12)));
			return new Vector2(x0 + ((float)num10 + num15 * (float)(num13 - num10)) * h, y0 + ((float)num11 + num15 * (float)(num14 - num11)) * h);
		}
		float V(int num9, int num10)
		{
			if ((uint)num9 >= (uint)nx || (uint)num10 >= (uint)ny)
			{
				return 1000f;
			}
			return v[num10 * nx + num9] - iso;
		}
		long Ver(int num10, int num9)
		{
			return ((long)(num9 + 1) * (long)W + (num10 + 1)) * 2 + 1;
		}
	}


    /// <summary>Signed area of closed polylines (outer counter-clockwise positive, holes negative).</summary>
    public static double Area(IEnumerable<float[]> polys)
    {
        double a = 0;
        foreach (var p in polys)
            for (int k = 0; k + 3 < p.Length; k += 2) a += (double)p[k] * p[k + 3] - (double)p[k + 2] * p[k + 1];
        return a / 2;
    }


    public static double Length(float[] p)
    {
        double l = 0;
        for (int k = 0; k + 3 < p.Length; k += 2) l += Math.Sqrt(Math.Pow(p[k + 2] - p[k], 2) + Math.Pow(p[k + 3] - p[k + 1], 2));
        return l;
    }
}


/// <summary>Scan lines inside closed polylines (even–odd), at an angle and spacing; optional stripes or checkerboard islands.</summary>
public static class Hatcher
{
    /// <summary>Segments (x1, y1, x2, y2…) of parallel lines at <paramref name="angleDeg"/>, clipped to the polygons.</summary>
    public static List<float> Lines(List<float[]> polys, double angleDeg, double spacing)
    {
        var res = new List<float>();
        if (polys.Count == 0) return res;
        float ca = (float)Math.Cos(angleDeg * Math.PI / 180), sa = (float)Math.Sin(angleDeg * Math.PI / 180), sp = (float)spacing;
        // rotated frame: x' along the lines, y' across them
        float ymin = float.MaxValue, ymax = float.MinValue;
        foreach (var p in polys)
            for (int k = 0; k < p.Length; k += 2) { float y = -sa * p[k] + ca * p[k + 1]; ymin = Math.Min(ymin, y); ymax = Math.Max(ymax, y); }
        int k0 = (int)MathF.Ceiling(ymin / sp), k1 = (int)MathF.Floor(ymax / sp);
        if (k1 < k0) return res;
        var buckets = new List<float>[k1 - k0 + 1];
        foreach (var p in polys)
            for (int k = 0; k + 3 < p.Length; k += 2)
            {
                float x1 = ca * p[k] + sa * p[k + 1], y1 = -sa * p[k] + ca * p[k + 1];
                float x2 = ca * p[k + 2] + sa * p[k + 3], y2 = -sa * p[k + 2] + ca * p[k + 3];
                if (y1 == y2) continue;
                float lo = Math.Min(y1, y2), hi = Math.Max(y1, y2);
                int a = Math.Max(k0, (int)MathF.Ceiling(lo / sp)), b = Math.Min(k1, (int)MathF.Ceiling(hi / sp) - 1);
                for (int line = a; line <= b; line++)
                {
                    float y = line * sp;
                    if (y < lo || y >= hi) continue;
                    float x = x1 + (y - y1) / (y2 - y1) * (x2 - x1);
                    (buckets[line - k0] ??= []).Add(x);
                }
            }
        for (int b = 0; b < buckets.Length; b++)
        {
            var xs = buckets[b];
            if (xs is null || xs.Count < 2) continue;
            xs.Sort();
            float y = (b + k0) * sp;
            for (int k = 0; k + 1 < xs.Count; k += 2)
            {
                float xa = xs[k], xb = xs[k + 1];
                if (xb - xa < 1e-4f) continue;
                Add(xa, xb, y);
            }
        }
        void Add(float xa, float xb, float y)
        {
            res.Add(ca * xa - sa * y); res.Add(sa * xa + ca * y);
            res.Add(ca * xb - sa * y); res.Add(sa * xb + ca * y);
        }
        return res;
    }

    /// <summary>Lines split at multiples of <paramref name="cell"/> along them (stripes), keeping pieces where <paramref name="keep"/>(i) holds.</summary>
    public static List<float> Split(List<float> seg, double angleDeg, double cell, Func<int, int, bool> keep)
    {
        float ca = (float)Math.Cos(angleDeg * Math.PI / 180), sa = (float)Math.Sin(angleDeg * Math.PI / 180), L = (float)cell;
        var res = new List<float>();
        for (int k = 0; k + 3 < seg.Count; k += 4)
        {
            float x1 = ca * seg[k] + sa * seg[k + 1], y = -sa * seg[k] + ca * seg[k + 1], x2 = ca * seg[k + 2] + sa * seg[k + 3];
            if (x2 < x1) (x1, x2) = (x2, x1);
            int row = (int)MathF.Floor(y / L);
            float a = x1;
            while (a < x2 - 1e-5f)
            {
                int col = (int)MathF.Floor(a / L + 1e-6f);
                float b = Math.Min(x2, (col + 1) * L);
                if (keep(col, row) && b - a > 1e-4f)
                {
                    res.Add(ca * a - sa * y); res.Add(sa * a + ca * y);
                    res.Add(ca * b - sa * y); res.Add(sa * b + ca * y);
                }
                a = b;
            }
        }
        return res;
    }

    public static double Length(List<float> s)
    {
        double l = 0;
        for (int k = 0; k + 3 < s.Count; k += 4) l += Math.Sqrt(Math.Pow(s[k + 2] - s[k], 2) + Math.Pow(s[k + 3] - s[k + 1], 2));
        return l;
    }
}

/// <summary>One layer to build: contours and scan lines of the parts, and of the supports.</summary>
public sealed class Layer
{
	public float Z;

	public List<float[]> PartContours = new List<float[]>();

	public float[] PartHatch = Array.Empty<float>();

	public float[] UpHatch = Array.Empty<float>();

	public float[] DownHatch = Array.Empty<float>();

	public List<float[]> SupportContours = new List<float[]>();

	public float[] SupportHatch = Array.Empty<float>();
}


public sealed class LayerStack
{
    public required BuildPlate Build { get; init; }
    public required double LayerMm { get; init; }
    public required Layer[] Layers { get; init; }
    public required string CliPath { get; init; }
}

public static class Slicer
{
	public sealed record Options(double Layer, int Contours, double BeamOffset, double HatchGap, double Hatch, string Strategy, double BaseAngle, double Rotation, double Cell, double SupportHatch, int DownLayers = 0, double DownHatch = 0.08, int UpLayers = 0, double UpHatch = 0.08)
	{
		public bool Zones
		{
			get
			{
				if (DownLayers <= 0)
				{
					return UpLayers > 0;
				}
				return true;
			}
		}
	}

	public static Layer[] Slice(BuildPlate build, Options o)
	{
		using (Trace.Lib("EVEREST", $"corte: contornos y rayado en paralelo ({Environment.ProcessorCount} hilos)"))
		{
			SdfStack sdf = new SdfStack(build.Parts.Voxels);
			SupportSet sup = build.Supports;
			float z = build.Parts.Max.Z;
			float val;
			if (sup != null)
			{
				SupportColumns columns = sup.Columns;
				if (columns != null && columns.Count > 0)
				{
					val = sup.Columns.Max.Z + (float)sup.Params.Penetration;
					goto IL_00d0;
				}
			}
			val = 0f;
			goto IL_00d0;
			IL_00d0:
			int num = (int)Math.Ceiling((double)Math.Max(z, val) / o.Layer - 1E-06);
			Layer[] layers = new Layer[num];
			Dictionary<int, float[]> kept = new Dictionary<int, float[]>();
			for (int i = 0; i < num; i += 24)
			{
				EvalCancel.Check();
				int num2 = Math.Min(num, i + 24);
				Dictionary<int, float[]> slices = new Dictionary<int, float[]>();
				for (int j = Math.Max(0, i - o.DownLayers); j < num2 + o.UpLayers; j++)
				{
					if (kept.TryGetValue(j, out float[] value))
					{
						slices[j] = value;
						continue;
					}
					float num3 = (float)(((double)j + 0.5) * o.Layer);
					slices[j] = ((num3 >= build.Parts.Min.Z - sdf.H && num3 <= build.Parts.Max.Z + sdf.H) ? sdf.SliceAt(num3) : Array.Empty<float>());
				}
				int[] fresh = slices.Keys.Where((int k) => !kept.ContainsKey(k) && slices[k].Length != 0).ToArray();
				float[][] flat = new float[fresh.Length][];
				float far = (float)(o.BeamOffset + (double)Math.Max(0, o.Contours) * o.Hatch + o.HatchGap) + 2f * sdf.H;
				Parallel.For(0, fresh.Length, new ParallelOptions
				{
					CancellationToken = EvalCancel.Current
				}, (int q) =>
				{
					flat[q] = InPlane(slices[fresh[q]], sdf, far);
				});
				for (int num4 = 0; num4 < fresh.Length; num4++)
				{
					slices[fresh[num4]] = flat[num4];
				}
				kept = (o.Zones ? slices : new Dictionary<int, float[]>());
				Parallel.For(i, num2, new ParallelOptions
				{
					CancellationToken = EvalCancel.Current
				}, (int k) =>
				{
					float z2 = (float)(((double)k + 0.5) * o.Layer);
					Layer layer = new Layer
					{
						Z = (float)((double)(k + 1) * o.Layer)
					};
					float[] array = slices[k];
					if (array.Length != 0)
					{
						PartLayer(layer, array, sdf, k, o, slices);
					}
					if (sup != null)
					{
						SupportColumns columns2 = sup.Columns;
						if (columns2 != null && columns2.Count > 0)
						{
							SupportLayer(layer, sup, z2, k, o);
						}
					}
					layers[k] = layer;
				});
			}
			return layers;
		}
	}

	private static float[] InPlane(float[] img, SdfStack s, float far)
	{
		float[] array = new float[img.Length];
		for (int i = 0; i < img.Length; i++)
		{
			array[i] = far * far;
		}
		foreach (float[] item in MarchingSquares.Contours(img, s.Nx, s.Ny, 0f, 0f, 0f, 1f))
		{
			for (int j = 0; j + 3 < item.Length; j += 2)
			{
				float num = item[j];
				float num2 = item[j + 1];
				float num3 = item[j + 2];
				float num4 = item[j + 3];
				float num5 = num3 - num;
				float num6 = num4 - num2;
				float num7 = num5 * num5 + num6 * num6;
				float num8 = far / s.H;
				int num9 = Math.Max(0, (int)MathF.Ceiling(Math.Min(num, num3) - num8));
				int num10 = Math.Min(s.Nx - 1, (int)MathF.Floor(Math.Max(num, num3) + num8));
				int num11 = Math.Max(0, (int)MathF.Ceiling(Math.Min(num2, num4) - num8));
				int num12 = Math.Min(s.Ny - 1, (int)MathF.Floor(Math.Max(num2, num4) + num8));
				for (int k = num11; k <= num12; k++)
				{
					for (int l = num9; l <= num10; l++)
					{
						float num13 = ((num7 > 1E-12f) ? Math.Clamp((((float)l - num) * num5 + ((float)k - num2) * num6) / num7, 0f, 1f) : 0f);
						float num14 = num + num13 * num5 - (float)l;
						float num15 = num2 + num13 * num6 - (float)k;
						float num16 = (num14 * num14 + num15 * num15) * s.H * s.H;
						ref float reference = ref array[k * s.Nx + l];
						if (num16 < reference)
						{
							reference = num16;
						}
					}
				}
			}
		}
		for (int m = 0; m < img.Length; m++)
		{
			array[m] = ((img[m] < 0f) ? (0f - MathF.Sqrt(array[m])) : MathF.Sqrt(array[m]));
		}
		return array;
	}


    static double AngleOf(int k, Options o) => (o.BaseAngle + k * o.Rotation) % 180;

	private static void PartLayer(Layer L, float[] img, SdfStack s, int k, Options o, Dictionary<int, float[]> slices)
	{
		for (int i = 0; i < o.Contours; i++)
		{
			L.PartContours.AddRange(MarchingSquares.Contours(img, s.Nx, s.Ny, 0f - (float)(o.BeamOffset + (double)i * o.Hatch), s.X0, s.Y0, s.H));
		}
		float iso = 0f - (float)(o.BeamOffset + (double)Math.Max(0, o.Contours - 1) * o.Hatch + o.HatchGap);
		if (!o.Zones)
		{
			L.PartHatch = Hatch(MarchingSquares.Contours(img, s.Nx, s.Ny, iso, s.X0, s.Y0, s.H), k, o).ToArray();
			return;
		}
		float[] below = ((o.DownLayers > 0) ? Uncovered(k - o.DownLayers, k - 1) : null);
		float[] above = ((o.UpLayers > 0) ? Uncovered(k + 1, k + o.UpLayers) : null);
		float lap = Math.Min(0.1f, -0.9f * iso);
		float[] f = new float[img.Length];
		double angleDeg = AngleOf(k, o);
		if (below != null)
		{
			L.DownHatch = Hatcher.Lines(Zone((int q) => 0f - below[q] - lap), angleDeg, o.DownHatch).ToArray();
		}
		if (above != null)
		{
			L.UpHatch = Hatcher.Lines(Zone((int q) =>
			{
				float val = 0f - above[q] - lap;
				float[] array = below;
				return Math.Max(val, (array != null) ? array[q] : (-1000f));
			}), angleDeg, o.UpHatch).ToArray();
		}
		L.PartHatch = Hatch(Zone((int q) =>
		{
			float[] array = below;
			float val = ((array != null) ? array[q] : (-1000f));
			float[] array2 = above;
			return Math.Max(val, (array2 != null) ? array2[q] : (-1000f));
		}), k, o).ToArray();
		float[] Uncovered(int from, int to)
		{
			float[] array = new float[img.Length];
			Array.Fill(array, -1000f);
			for (int j = from; j <= to; j++)
			{
				if (j >= 0)
				{
					float[] valueOrDefault = slices.GetValueOrDefault(j);
					if (valueOrDefault == null || valueOrDefault.Length == 0)
					{
						Array.Fill(array, 1000f);
						break;
					}
					for (int l = 0; l < array.Length; l++)
					{
						array[l] = Math.Max(array[l], valueOrDefault[l]);
					}
				}
			}
			return array;
		}
		List<float[]> Zone(Func<int, float> v)
		{
			bool flag = false;
			for (int j = 0; j < f.Length; j++)
			{
				f[j] = Math.Max(img[j] - iso, v(j));
				flag |= f[j] < 0f;
			}
			if (!flag)
			{
				return new List<float[]>();
			}
			return MarchingSquares.Contours(f, s.Nx, s.Ny, 0f, s.X0, s.Y0, s.H);
		}
	}


    static List<float> Hatch(List<float[]> region, int k, Options o)
    {
        double a = AngleOf(k, o);
        switch (o.Strategy)
        {
            case "franjas":
                return Hatcher.Split(Hatcher.Lines(region, a, o.Hatch), a, o.Cell, (_, _) => true);
            case "islas":
                // checkerboard: even islands scanned along a, odd islands across (a + 90°)
                var along = Hatcher.Split(Hatcher.Lines(region, a, o.Hatch), a, o.Cell, (i, j) => ((i + j) & 1) == 0);
                var across = Hatcher.Split(Hatcher.Lines(region, a + 90, o.Hatch), a + 90, o.Cell, (i, j) => ((i - j) & 1) == 0);
                along.AddRange(across);
                return along;
            default:
                return Hatcher.Lines(region, a, o.Hatch);
        }
    }

	private static void SupportLayer(Layer L, SupportSet sup, float z, int k, Options o)
	{
		List<float> list = new List<float>();
		List<float[]> list2 = new List<float[]>();
		sup.Layer(z, list, list2);
		L.SupportContours.AddRange(list2);
		if (sup.Solid != null)
		{
			SupportColumns columns = sup.Columns;
			float topExtra = (float)sup.Params.Penetration;
			float[] array = new float[columns.Nx * columns.Ny];
			bool flag = false;
			for (int i = 0; i < columns.Ny; i++)
			{
				for (int j = 0; j < columns.Nx; j++)
				{
					int num = columns.Find(columns.X0 + ((float)j + 0.5f) * columns.H, columns.Y0 + ((float)i + 0.5f) * columns.H, z, topExtra);
					bool flag2 = num >= 0 && sup.Regions[columns.Region[num]].Type == "macizo";
					array[i * columns.Nx + j] = (flag2 ? (-0.5f) : 0.5f);
					flag |= flag2;
				}
			}
			if (flag)
			{
				List<float[]> list3 = MarchingSquares.Contours(array, columns.Nx, columns.Ny, 0f, columns.X0 + columns.H / 2f, columns.Y0 + columns.H / 2f, columns.H);
				L.SupportContours.AddRange(list3);
				list.AddRange(Hatcher.Lines(list3, AngleOf(k, o), o.SupportHatch));
			}
		}
		if (sup.Branches.Count > 0)
		{
			List<float[]> list4 = list2.Where((float[] q) => MarchingSquares.Area(Lista.De<float[]>(q)) > 0.8).ToList();
			if (list4.Count > 0)
			{
				list.AddRange(Hatcher.Lines(list4, AngleOf(k, o), o.SupportHatch));
			}
		}
		L.SupportHatch = list.ToArray();
	}

	public static void WriteCli(string path, Layer[] layers, BuildPlate b)
	{
		using (Trace.Lib("EVEREST", "escribir CLI"))
		{
			using StreamWriter streamWriter = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			Vector3 min = b.Min;
			Vector3 max = b.Max;
			streamWriter.WriteLine("$$HEADERSTART");
			streamWriter.WriteLine("$$ASCII");
			streamWriter.WriteLine("$$UNITS/00000000.001000");
			streamWriter.WriteLine("$$VERSION/200");
			streamWriter.WriteLine("$$LABEL/1,part");
			streamWriter.WriteLine("$$LABEL/2,support");
			if (layers.Any((Layer L) => L.UpHatch.Length != 0 || L.DownHatch.Length != 0))
			{
				streamWriter.WriteLine("$$LABEL/3,upskin");
				streamWriter.WriteLine("$$LABEL/4,downskin");
			}
			streamWriter.WriteLine($"$$DATE/{DateTime.Now:ddMMyy}");
			streamWriter.WriteLine($"$$DIMENSION/{U(min.X)},{U(min.Y)},{U(0f)},{U(max.X)},{U(max.Y)},{U(max.Z)}");
			streamWriter.WriteLine($"$$LAYERS/{layers.Length:D6}");
			streamWriter.WriteLine("$$HEADEREND");
			streamWriter.WriteLine("$$GEOMETRYSTART");
			StringBuilder sb = new StringBuilder();
			foreach (Layer layer in layers)
			{
				sb.Clear();
				sb.Append("$$LAYER/").Append(U(layer.Z)).Append('\n');
				foreach (float[] partContour in layer.PartContours)
				{
					Poly(1, partContour);
				}
				Hatches(1, layer.PartHatch);
				Hatches(3, layer.UpHatch);
				Hatches(4, layer.DownHatch);
				foreach (float[] supportContour in layer.SupportContours)
				{
					Poly(2, supportContour);
				}
				Hatches(2, layer.SupportHatch);
				streamWriter.Write(sb.ToString());
			}
			streamWriter.WriteLine("$$GEOMETRYEND");
			void Hatches(int id, float[] s)
			{
				if (s.Length != 0)
				{
					sb.Append("$$HATCHES/").Append(id).Append(',')
						.Append(s.Length / 4);
					foreach (float v in s)
					{
						sb.Append(',').Append(U(v));
					}
					sb.Append('\n');
				}
			}
			void Poly(int id, float[] p)
			{
				int value = p.Length / 2;
				double num2 = 0.0;
				for (int i = 0; i + 3 < p.Length; i += 2)
				{
					num2 += (double)p[i] * (double)p[i + 3] - (double)p[i + 2] * (double)p[i + 1];
				}
				sb.Append("$$POLYLINE/").Append(id).Append(',')
					.Append((num2 >= 0.0) ? 1 : 0)
					.Append(',')
					.Append(value);
				for (int j = 0; j < p.Length; j++)
				{
					sb.Append(',').Append(U(p[j]));
				}
				sb.Append('\n');
			}
		}
		static int U(float v)
		{
			return (int)Math.Round(v * 1000f);
		}
	}

	public static List<(float z, List<float[]> polys, int hatches)> ReadCli(string path, int label)
	{
		List<(float, List<float[]>, int)> list = new List<(float, List<float[]>, int)>();
		double num = 1.0;
		List<float[]> list2 = null;
		float item = 0f;
		int num2 = 0;
		foreach (string item2 in File.ReadLines(path))
		{
			string text = item2.Trim();
			if (text.StartsWith("$$UNITS/"))
			{
				num = double.Parse(text.Substring(8), CultureInfo.InvariantCulture);
			}
			else if (text.StartsWith("$$LAYER/"))
			{
				if (list2 != null)
				{
					list.Add((item, list2, num2));
				}
				list2 = new List<float[]>();
				num2 = 0;
				item = (float)(double.Parse(text.Substring(8), CultureInfo.InvariantCulture) * num);
			}
			else if (text.StartsWith("$$POLYLINE/") && list2 != null)
			{
				string[] array = text.Substring(11).Split(',');
				if (int.Parse(array[0]) == label)
				{
					int num3 = int.Parse(array[2]);
					float[] array2 = new float[2 * num3];
					for (int i = 0; i < 2 * num3; i++)
					{
						array2[i] = (float)(double.Parse(array[3 + i], CultureInfo.InvariantCulture) * num);
					}
					list2.Add(array2);
				}
			}
			else if (text.StartsWith("$$HATCHES/") && list2 != null)
			{
				string[] array3 = text.Substring(10).Split(',', 3);
				if (int.Parse(array3[0]) == label)
				{
					num2 += int.Parse(array3[1]);
				}
			}
		}
		if (list2 != null)
		{
			list.Add((item, list2, num2));
		}
		return list;
	}

	public static double Verify(string cli, BuildPlate b, Options o, Layer[] layers)
	{
		SdfStack sdf;
		using (Trace.Lib("EVEREST", "comprobar el CLI releyéndolo"))
		{
			List<(float, List<float[]>, int)> list = ReadCli(cli, 1);
			if (list.Count != layers.Length)
			{
				return 100.0;
			}
			sdf = new SdfStack(b.Parts.Voxels);
			double num = 0.0;
			int num2 = Math.Max(1, layers.Length / 24);
			double num3 = 4f * sdf.H * sdf.H * 25f;
			for (int i = 0; i < layers.Length; i += num2)
			{
				float num4 = (float)(((double)i + 0.5) * o.Layer);
				if (num4 < b.Parts.Min.Z || num4 > b.Parts.Max.Z)
				{
					continue;
				}
				double num5 = AreaAt(num4);
				double num6 = AreaAt(num4 - 2f * sdf.H);
				double num7 = AreaAt(num4 + 2f * sdf.H);
				if (!(num5 < num3) && !(Math.Abs(num6 - num5) > 0.01 * num5) && !(Math.Abs(num7 - num5) > 0.01 * num5))
				{
					double num8 = MarchingSquares.Area(list[i].Item2);
					if ((double)Math.Abs(list[i].Item1 - layers[i].Z) > 0.001)
					{
						return 100.0;
					}
					num = Math.Max(num, Math.Abs(num8 - num5) / num5 * 100.0);
				}
			}
			return num;
		}
		double AreaAt(float z)
		{
			double num9 = 0.0;
			double num10 = (double)sdf.H * (double)sdf.H;
			float[] array = sdf.SliceAt(z);
			foreach (float num11 in array)
			{
				num9 += Math.Clamp(0.5 - ((double)num11 + o.BeamOffset) / (double)sdf.H, 0.0, 1.0) * num10;
			}
			return num9;
		}
	}
}


public sealed class SliceNode : NodeType
{
	private static readonly ParamOption[] Strategies = new ParamOption[3]
	{
		new ParamOption("alterno", "Alterno (líneas paralelas)"),
		new ParamOption("franjas", "Franjas"),
		new ParamOption("islas", "Islas (tablero de ajedrez)")
	};

    public override string Id => "proc.slice";

    public override string Label => "Corte y rayado";

    public override string Category => "Preparación";

    public override string DefaultGroup => "fabricacion";

	public override string Description => "Corta la placa en capas y genera las trayectorias del láser: contornos (con compensación del haz) y rayado (alterno, por franjas o por islas), y los soportes como pasadas sueltas. Puede dar un rayado propio a las caras de abajo y de arriba (down-skin y up-skin). Calcula el tiempo de construcción, escribe el CLI y lo vuelve a leer para comprobar que coincide con la pieza. En el visor puedes recorrer las capas. Ejemplo: capa de 40 µm, 1 contorno, islas de 5 mm girando 67° por capa.";

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[17]
			{
				new ParamDef("layer", "Espesor de capa", ParamKind.Number, 0.0, 0.0, 500.0, "µm. 0 = el de la máquina"),
				new ParamDef("contours", "Contornos", ParamKind.Integer, 1.0, 0.0, 5.0, "Pasadas de contorno por capa (por dentro de la anterior, a la distancia entre pasadas)"),
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null,
				null
			};
			IReadOnlyList<ParamOption> strategies = Strategies;
			array[2] = new ParamDef("strategy", "Estrategia de rayado", ParamKind.Text, 0.0, null, null, "Alterno: líneas paralelas que giran cada capa. Franjas: el rayado se corta en bandas (menos tensión en piezas grandes). Islas: cuadros alternos a 90°, como un tablero (reparte el calor)", "alterno", strategies);
			array[3] = new ParamDef("rotation", "Giro por capa", ParamKind.Angle, 67.0, 0.0, 180.0, "Grados que gira el rayado de una capa a la siguiente. 67° es lo habitual: tarda mucho en repetirse");
			array[4] = new ParamDef("base_angle", "Ángulo inicial", ParamKind.Angle, 0.0, 0.0, 180.0);
			array[5] = new ParamDef("cell", "Franja o isla", ParamKind.Length, 5.0, 0.5, 100.0, "mm de ancho de franja o lado de isla");
			array[6] = new ParamDef("hatch_gap", "Separación contorno–rayado", ParamKind.Length, 0.05, 0.0, 2.0, "mm entre el último contorno y el comienzo del rayado");
			array[7] = new ParamDef("zones", "Rayado por zonas", ParamKind.Bool, 0.0, null, null, "Sí: lo que no tiene nada debajo (down-skin) o encima (up-skin) lleva su propio rayado, y sale en el CLI con su etiqueta (upskin, downskin) para darle sus parámetros en la máquina");
			array[8] = new ParamDef("down_layers", "Down-skin: capas", ParamKind.Integer, 3.0, 0.0, 30.0, "Cuántas capas por encima del vacío cuentan como down-skin. Solo con «Rayado por zonas»");
			array[9] = new ParamDef("down_hatch", "Down-skin: distancia entre pasadas", ParamKind.Length, 0.08, 0.01, 1.0);
			array[10] = new ParamDef("down_v", "Down-skin: velocidad", ParamKind.Number, 1600.0, 10.0, 20000.0, "mm/s. Con menos energía el baño se hunde menos en el polvo y cuelga menos escoria. Valor de partida genérico: ajústalo con probetas");
			array[11] = new ParamDef("down_power", "Down-skin: potencia", ParamKind.Number, 150.0, 10.0, 5000.0, "W. Para la densidad de energía que se indica en el resultado");
			array[12] = new ParamDef("up_layers", "Up-skin: capas", ParamKind.Integer, 2.0, 0.0, 30.0, "Cuántas capas bajo una superficie superior cuentan como up-skin. Solo con «Rayado por zonas»");
			array[13] = new ParamDef("up_hatch", "Up-skin: distancia entre pasadas", ParamKind.Length, 0.08, 0.01, 1.0);
			array[14] = new ParamDef("up_v", "Up-skin: velocidad", ParamKind.Number, 900.0, 10.0, 20000.0, "mm/s. Despacio y con pasadas juntas la cara de arriba queda más lisa. Valor de partida genérico");
			array[15] = new ParamDef("up_power", "Up-skin: potencia", ParamKind.Number, 250.0, 10.0, 5000.0, "W");
			array[16] = new ParamDef("support_hatch", "Rayado de soportes macizos", ParamKind.Length, 0.2, 0.02, 5.0, "mm entre pasadas en soportes macizos");
			return Lista.De<ParamDef>(array);
		}
	}


    public override IReadOnlyList<PortDef> Inputs => [new("build", "Placa", PortTypes.Build)];

    public override IReadOnlyList<PortDef> Outputs => [new("layers", "Capas", PortTypes.Layers)];

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		BuildPlate buildPlate = i.Port<BuildPlate>("build");
		MachineProfile machine = buildPlate.Machine;
		bool flag = i.P("zones") >= 0.5;
		Slicer.Options o = new Slicer.Options((i.P("layer") > 0.0) ? (i.P("layer") / 1000.0) : machine.LayerMm, (int)i.P("contours"), machine.ContourOffsetMm, i.P("hatch_gap"), machine.HatchMm, (i.T("strategy") == "") ? "alterno" : i.T("strategy"), i.P("base_angle"), i.P("rotation"), i.P("cell"), i.P("support_hatch"), flag ? ((int)i.P("down_layers")) : 0, i.P("down_hatch"), flag ? ((int)i.P("up_layers")) : 0, i.P("up_hatch"));
		Layer[] array = Slicer.Slice(buildPlate, o);
		string text = ctx.KernelAs<GeometryKernel>().NewWorkFile("capas", ".cli");
		Slicer.WriteCli(text, array, buildPlate);
		double value = Slicer.Verify(text, buildPlate, o, array);
		double num = 0.0;
		double num2 = 0.0;
		double num3 = 0.0;
		double num4 = 0.0;
		double num5 = 0.0;
		long num6 = 0L;
		Layer[] array2 = array;
		foreach (Layer layer in array2)
		{
			for (int k = 0; k + 3 < layer.PartHatch.Length; k += 4)
			{
				num3 += Math.Sqrt(Math.Pow(layer.PartHatch[k + 2] - layer.PartHatch[k], 2.0) + Math.Pow(layer.PartHatch[k + 3] - layer.PartHatch[k + 1], 2.0));
			}
			for (int l = 0; l + 3 < layer.SupportHatch.Length; l += 4)
			{
				num5 += Math.Sqrt(Math.Pow(layer.SupportHatch[l + 2] - layer.SupportHatch[l], 2.0) + Math.Pow(layer.SupportHatch[l + 3] - layer.SupportHatch[l + 1], 2.0));
			}
			for (int m = 0; m + 3 < layer.UpHatch.Length; m += 4)
			{
				num += Math.Sqrt(Math.Pow(layer.UpHatch[m + 2] - layer.UpHatch[m], 2.0) + Math.Pow(layer.UpHatch[m + 3] - layer.UpHatch[m + 1], 2.0));
			}
			for (int n = 0; n + 3 < layer.DownHatch.Length; n += 4)
			{
				num2 += Math.Sqrt(Math.Pow(layer.DownHatch[n + 2] - layer.DownHatch[n], 2.0) + Math.Pow(layer.DownHatch[n + 3] - layer.DownHatch[n + 1], 2.0));
			}
			num6 += layer.UpHatch.Length / 4 + layer.DownHatch.Length / 4;
			foreach (float[] partContour in layer.PartContours)
			{
				num4 += MarchingSquares.Length(partContour);
			}
			foreach (float[] supportContour in layer.SupportContours)
			{
				num5 += MarchingSquares.Length(supportContour);
			}
			num6 += layer.PartHatch.Length / 4 + layer.SupportHatch.Length / 4 + layer.PartContours.Count + layer.SupportContours.Count;
		}
		double num7 = (num3 / machine.VHatch + num / i.P("up_v") + num2 / i.P("down_v") + num4 / machine.VContour + num5 / machine.VSupport + (double)num6 * 0.0003) / (double)Math.Max(1, machine.Lasers);
		double num8 = num7 + (double)array.Length * machine.RecoatS;
		NodeOutputs nodeOutputs = new NodeOutputs();
		nodeOutputs.Values["layers"] = new LayerStack
		{
			Build = buildPlate,
			LayerMm = o.Layer,
			Layers = array,
			CliPath = text
		};
		nodeOutputs.Metrics["layers"] = array.Length;
		nodeOutputs.Metrics["build_time_h"] = Math.Round(num8 / 3600.0, 2);
		nodeOutputs.Metrics["scan_time_h"] = Math.Round(num7 / 3600.0, 2);
		nodeOutputs.Metrics["recoat_time_h"] = Math.Round((double)array.Length * machine.RecoatS / 3600.0, 2);
		nodeOutputs.Metrics["hatch_length_m"] = Math.Round(num3 / 1000.0, 1);
		nodeOutputs.Metrics["energy_core_j_mm3"] = E(machine.PowerW, machine.VHatch, machine.HatchMm);
		if (flag)
		{
			nodeOutputs.Metrics["down_skin_length_m"] = Math.Round(num2 / 1000.0, 2);
			nodeOutputs.Metrics["up_skin_length_m"] = Math.Round(num / 1000.0, 2);
			nodeOutputs.Metrics["energy_down_j_mm3"] = E(i.P("down_power"), i.P("down_v"), o.DownHatch);
			nodeOutputs.Metrics["energy_up_j_mm3"] = E(i.P("up_power"), i.P("up_v"), o.UpHatch);
		}
		nodeOutputs.Metrics["contour_length_m"] = Math.Round(num4 / 1000.0, 1);
		nodeOutputs.Metrics["support_length_m"] = Math.Round(num5 / 1000.0, 1);
		nodeOutputs.Metrics["cli_check_error_pct"] = Math.Round(value, 2);
		return nodeOutputs;
		double E(double w, double v, double h)
		{
			return Math.Round(w / (v * h * o.Layer), 1);
		}
	}
}

