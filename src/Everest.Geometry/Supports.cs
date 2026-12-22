using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Everest.Geometry;

/// <summary>
/// The parts as signed-distance slices on their voxel lattice: slice k is at z = Z0 + k·H and pixel (x, y) at
/// (X0 + x·H, Y0 + y·H). Read once (the library call is not used from several threads) and then shared read-only.
/// </summary>
public sealed class SdfStack
{
	public float X0;

	public float Y0;

	public float Z0;

	public float H;

	public int Nx;

	public int Ny;

	public int Nz;

	private readonly Voxels _v;

	public SdfStack(Voxels v)
	{
		_v = v;
		H = v.lib.fVoxelSize;
		v.GetVoxelDimensions(out var _, out var _, out var _, out Nx, out Ny, out Nz);
		Vector3 vector = v.vecZSliceOrigin();
		X0 = vector.X;
		Y0 = vector.Y;
		Z0 = vector.Z;
	}

	public float[] Slice(int k)
	{
		ImageGrayScale img = new ImageGrayScale(Nx, Ny);
		if (k < 0 || k >= Nz)
		{
			Array.Fill(img.m_afValues, 1000f);
			return img.m_afValues;
		}
		_v.PkSlice(k, ref img);
		return img.m_afValues;
	}


    /// <summary>Slice at any height, linear between the two voxel slices around it.</summary>
    public float[] SliceAt(float z)
    {
        float f = (z - Z0) / H;
        int k = (int)MathF.Floor(f);
        float t = f - k;
        var a = Slice(k);
        if (t < 1e-4f) return a;
        var b = Slice(k + 1);
        var r = new float[a.Length];
        for (int i = 0; i < r.Length; i++) r[i] = a[i] + t * (b[i] - a[i]);
        return r;
    }
}


public sealed record SupportParams(double AngleDeg, bool OnlyPlate, double MinArea, double PointArea, double LineWidth, double MinHeight, double Resolution, string SurfaceType, double SpacingX, double SpacingY, double HatchAngle, double ToothHeight, double ToothTop, double ToothBase, double ToothGap, double Penetration, bool BottomTeeth, double FragInterval, double FragGap, double PerfWidth, double PerfHeight, bool Border, double ConeTop, double ConeBase, double ConeSpacing, double WallThickness, string Overrides, double TreeSpacing = 3.0, double TreeAngle = 40.0, double TreeBranch = 1.2, double TreeTrunk = 4.0, double TreeClearance = 0.8)
{
	public static SupportParams Default(double angle)
	{
		return new SupportParams(angle, OnlyPlate: false, 0.2, 2.0, 1.2, 0.3, 0.2, "bloque", 1.0, 1.0, 45.0, 0.8, 0.2, 0.8, 0.2, 0.1, BottomTeeth: true, 6.0, 0.6, 0.0, 1.0, Border: true, 0.4, 1.4, 2.5, 0.2, "");
	}

	public Dictionary<int, string> OverrideMap()
	{
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		string[] array = (Overrides ?? "").Split(new char[2] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		for (int i = 0; i < array.Length; i++)
		{
			string[] array2 = array[i].Split('=', 2, StringSplitOptions.TrimEntries);
			if (array2.Length == 2 && int.TryParse(array2[0], out var result) && SupportSet.Types.Contains(array2[1]))
			{
				dictionary[result] = array2[1];
			}
		}
		return dictionary;
	}
}


/// <summary>
/// Where supports go: for each column of the XY grid, the height intervals between a downward-facing surface that needs
/// support (flatter than the critical angle) and what is below it (the plate, or the part when allowed). Columns are
/// stored compactly (CSR). The same intervals drive the 3D support body, the scan vectors of each layer and the
/// simulation.
/// </summary>
public sealed class SupportColumns
{
	public float X0;

	public float Y0;

	public float H;

	public int Nx;

	public int Ny;

	public int[] Start = Array.Empty<int>();

	public float[] Bottom = Array.Empty<float>();

	public float[] Top = Array.Empty<float>();

	public bool[] OnPart = Array.Empty<bool>();

	public int[] Region = Array.Empty<int>();

	public Vector3 Min;

	public Vector3 Max;


    public int Count => Top.Length;


    /// <summary>Index of the interval in the column under p that contains z (−1 if none). Top is extended by <paramref name="topExtra"/>.</summary>
    public int Find(float x, float y, float z, float topExtra = 0)
    {
        int ix = (int)MathF.Floor((x - X0) / H), iy = (int)MathF.Floor((y - Y0) / H);
        if ((uint)ix >= (uint)Nx || (uint)iy >= (uint)Ny) return -1;
        int c = iy * Nx + ix;
        for (int k = Start[c]; k < Start[c + 1]; k++) if (z >= Bottom[k] && z <= Top[k] + topExtra) return k;
        return -1;
    }

	public int Of(float x, float y, int r, int reach = 0)
	{
		int num = (int)MathF.Floor((x - X0) / H);
		int num2 = (int)MathF.Floor((y - Y0) / H);
		for (int i = 0; i <= reach; i++)
		{
			for (int j = num2 - i; j <= num2 + i; j++)
			{
				for (int k = num - i; k <= num + i; k++)
				{
					if (Math.Max(Math.Abs(k - num), Math.Abs(j - num2)) != i || (uint)k >= (uint)Nx || (uint)j >= (uint)Ny)
					{
						continue;
					}
					int num3 = j * Nx + k;
					for (int l = Start[num3]; l < Start[num3 + 1]; l++)
					{
						if (Region[l] == r)
						{
							return l;
						}
					}
				}
			}
		}
		return -1;
	}
}


/// <summary>Supports of a build: where they are (columns), their design (type, walls, teeth, perforations) and the 3D body.</summary>
public sealed class SupportSet
{
	public static readonly string[] Types = new string[6] { "bloque", "linea", "conos", "arbol", "macizo", "ninguno" };

    public required SupportColumns Columns { get; init; }

    public required SupportParams Params { get; init; }

	public required List<SupportRegion> Regions { get; init; }

	public required List<SupportWall> Walls { get; init; }

	public required List<SupportCone> Cones { get; init; }

	public List<SupportBranch> Branches { get; init; } = new List<SupportBranch>();

	public int Unreached { get; init; }

	public Solid? Solid { get; init; }

	public required PartMesh Part { get; init; }

	public required int[] PartRegion { get; init; }

    /// <summary>Stiffness of the support region relative to solid metal, for the process simulation.</summary>
    public double RelativeDensity { get; init; }

	public Vector3 Min
	{
		get
		{
			if (Columns.Count <= 0)
			{
				return Vector3.Zero;
			}
			return Columns.Min;
		}
	}

	public Vector3 Max
	{
		get
		{
			if (Columns.Count <= 0)
			{
				return Vector3.Zero;
			}
			return Columns.Max + new Vector3(0f, 0f, (float)Params.Penetration);
		}
	}

	public static SupportSet Build(Library lib, Solid parts, SupportParams p)
	{
		int[] parent;
		using (Trace.Lib("EVEREST", "soportes: regiones, columnas y paredes"))
		{
			using Mesh m = Prep.MeshOf(lib, parts);
			PartMesh partMesh = PartMesh.From(m);
			bool flag = parts.Source != null;
			Vector3[] array = (flag ? partMesh.N : partMesh.SmoothNormals());
			int tris = partMesh.Tris;
			float num = (float)Math.Cos(p.AngleDeg * Math.PI / 180.0);
			float num2 = (flag ? 0.02f : (1.5f * lib.fVoxelSize));
			float num3 = (float)Math.Cos(Math.Min(89.0, p.AngleDeg + 8.0) * Math.PI / 180.0);
			bool[] over = new bool[tris];
			bool[] array2 = new bool[tris];
			for (int i = 0; i < tris; i++)
			{
				float num4 = Math.Max(partMesh.V[partMesh.T[3 * i]].Z, Math.Max(partMesh.V[partMesh.T[3 * i + 1]].Z, partMesh.V[partMesh.T[3 * i + 2]].Z));
				over[i] = array[i].Z < 0f - num && num4 > num2;
				array2[i] = array[i].Z < 0f - num3 && num4 > num2;
			}
			List<int>[] array3 = new List<int>[partMesh.V.Length];
			List<int>[] array4;
			for (int j = 0; j < tris; j++)
			{
				for (int k = 0; k < 3; k++)
				{
					array4 = array3;
					int num5 = partMesh.T[3 * j + k];
					(array4[num5] ?? (array4[num5] = new List<int>())).Add(j);
				}
			}
			Queue<int> queue = new Queue<int>(from num20 in Enumerable.Range(0, tris)
				where over[num20]
				select num20);
			while (queue.Count > 0)
			{
				int num6 = queue.Dequeue();
				for (int num7 = 0; num7 < 3; num7++)
				{
					foreach (int item in array3[partMesh.T[3 * num6 + num7]])
					{
						if (!over[item] && array2[item])
						{
							over[item] = true;
							queue.Enqueue(item);
						}
					}
				}
			}
			parent = Enumerable.Range(0, tris).ToArray();
			array4 = array3;
			foreach (List<int> list in array4)
			{
				if (list == null)
				{
					continue;
				}
				int num8 = -1;
				foreach (int item2 in list)
				{
					if (over[item2])
					{
						if (num8 < 0)
						{
							num8 = item2;
						}
						else
						{
							parent[Root(item2)] = Root(num8);
						}
					}
				}
			}
			Dictionary<int, SupportRegion> dictionary = new Dictionary<int, SupportRegion>();
			List<SupportRegion> list2 = new List<SupportRegion>();
			for (int num9 = 0; num9 < tris; num9++)
			{
				if (!over[num9])
				{
					continue;
				}
				int key = Root(num9);
				if (!dictionary.TryGetValue(key, out var value))
				{
					value = (dictionary[key] = new SupportRegion
					{
						Id = list2.Count,
						Low = new Vector3(0f, 0f, float.MaxValue)
					});
					list2.Add(value);
				}
				value.Tris.Add(num9);
				value.Area += partMesh.A[num9];
				value.ProjArea += partMesh.A[num9] * Math.Abs(partMesh.N[num9].Z);
				for (int num10 = 0; num10 < 3; num10++)
				{
					Vector3 low = partMesh.V[partMesh.T[3 * num9 + num10]];
					if (low.Z < value.Low.Z)
					{
						value.Low = low;
					}
				}
			}
			foreach (Vector3 item3 in LocalMinima(partMesh, over, num2, (float)p.Resolution))
			{
				list2.Add(new SupportRegion
				{
					Id = list2.Count,
					Kind = "punto",
					Low = item3,
					Center = new Vector2(item3.X, item3.Y)
				});
			}
			list2.RemoveAll((SupportRegion r) => r.Kind != "punto" && r.ProjArea < p.MinArea);
			for (int num11 = 0; num11 < list2.Count; num11++)
			{
				list2[num11].Id = num11;
			}
			foreach (SupportRegion item4 in list2)
			{
				if (!(item4.Kind == "punto"))
				{
					Shape(partMesh, item4);
					ref string kind = ref item4.Kind;
					string text;
					if (item4.ProjArea < p.PointArea)
					{
						text = "punto";
					}
					else
					{
						text = (((double)item4.Width < p.LineWidth) ? "linea" : "superficie");
					}
					kind = text;
				}
			}
			Dictionary<int, string> dictionary2 = p.OverrideMap();
			foreach (SupportRegion item5 in list2)
			{
				SupportRegion supportRegion2 = item5;
				string type;
				if (dictionary2.TryGetValue(item5.Id, out var value2))
				{
					type = value2;
				}
				else
				{
					string text2;
					if (p.SurfaceType == "arbol")
					{
						text2 = "arbol";
					}
					else
					{
						string kind2 = item5.Kind;
						string text3;
						if (kind2 == "punto")
						{
							text3 = "conos";
						}
						else
						{
							text3 = ((!(kind2 == "linea")) ? p.SurfaceType : "linea");
						}
						text2 = text3;
					}
					type = text2;
				}
				supportRegion2.Type = type;
			}
			int[] array5 = Enumerable.Repeat(-1, tris).ToArray();
			foreach (SupportRegion item6 in list2)
			{
				foreach (int tri in item6.Tris)
				{
					array5[tri] = item6.Id;
				}
			}
			SupportColumns cols = BuildColumns(partMesh, list2, p);
			for (int num12 = 0; num12 < cols.Count; num12++)
			{
				list2[cols.Region[num12]].Cells++;
			}
			List<SupportWall> walls = new List<SupportWall>();
			List<SupportCone> cones = new List<SupportCone>();
			foreach (SupportRegion item7 in list2)
			{
				EvalCancel.Check();
				switch (item7.Type)
				{
				case "bloque":
					BlockWalls(cols, item7, p, walls);
					break;
				case "linea":
					LineWall(cols, partMesh, item7, p, walls);
					break;
				case "conos":
					MakeCones(cols, partMesh, item7, p, cones);
					break;
				}
			}
			List<SupportBranch> list3 = new List<SupportBranch>();
			int unreached = 0;
			if (list2.Any((SupportRegion r) => r.Type == "arbol"))
			{
				TreeSupport.Build(new SdfStack(parts.Voxels), cols, list2, p, parts.Max.Z, list3, cones, out unreached);
			}
			Solid solid = null;
			if (list2.Any((SupportRegion r) => r.Type == "macizo") && cols.Count > 0)
			{
				HashSet<int> solidIds = (from r in list2
					where r.Type == "macizo"
					select r.Id).ToHashSet();
				float pen = (float)p.Penetration;
				solid = new Solid(ParallelImplicit.Render(lib, (Vector3 q) =>
				{
					int num20 = cols.Find(q.X, q.Y, q.Z, pen);
					return (num20 < 0 || !solidIds.Contains(cols.Region[num20])) ? (cols.H / 2f) : ((0f - cols.H) / 2f);
				}, cols.Min - new Vector3(lib.fVoxelSize), cols.Max + new Vector3(lib.fVoxelSize, lib.fVoxelSize, pen + lib.fVoxelSize)));
				if (solid.IsEmpty)
				{
					solid = null;
				}
			}
			double wallThickness = p.WallThickness;
			double num13 = 0.0;
			double num14 = 0.0;
			double num15 = ((IEnumerable<SupportBranch>)list3).Sum((Func<SupportBranch, double>)((SupportBranch b) => Frustum(b.B.Z - b.A.Z, b.RA, b.RB)));
			double num16 = 0.0;
			for (int num17 = 0; num17 < cols.Count; num17++)
			{
				if (list2[cols.Region[num17]].Type == "arbol")
				{
					num16 += (double)((cols.Top[num17] - cols.Bottom[num17]) * cols.H * cols.H);
				}
			}
			foreach (SupportRegion item8 in list2)
			{
				double num18 = item8.Type switch
				{
					"macizo" => 1.0, 
					"bloque" => Math.Min(1.0, wallThickness / p.SpacingX + wallThickness / p.SpacingY - wallThickness * wallThickness / (p.SpacingX * p.SpacingY)), 
					"conos" => Math.PI * Math.Pow((p.ConeTop + p.ConeBase) / 4.0, 2.0) / (p.ConeSpacing * p.ConeSpacing), 
					"arbol" => (num16 > 0.0) ? Math.Min(1.0, num15 / num16) : 0.0, 
					"linea" => 0.3, 
					_ => 0.0, 
				};
				double num19 = Math.Max(item8.ProjArea, 0.1);
				num13 += num19;
				num14 += num19 * num18;
			}
			return new SupportSet
			{
				Columns = cols,
				Params = p,
				Regions = list2,
				Walls = walls,
				Cones = cones,
				Branches = list3,
				Unreached = unreached,
				Solid = solid,
				Part = partMesh,
				PartRegion = array5,
				RelativeDensity = ((num13 > 0.0) ? Math.Clamp(num14 / num13, 0.02, 1.0) : 0.3)
			};
		}
		int Root(int a)
		{
			while (parent[a] != a)
			{
				a = (parent[a] = parent[parent[a]]);
			}
			return a;
		}
	}

	private static List<Vector3> LocalMinima(PartMesh pm, bool[] over, float zFloor, float tol)
	{
		List<int>[] array = new List<int>[pm.V.Length];
		bool[] array2 = new bool[pm.V.Length];
		for (int i = 0; i < pm.Tris; i++)
		{
			for (int j = 0; j < 3; j++)
			{
				int num = pm.T[3 * i + j];
				List<int>[] array3 = array;
				int num2 = num;
				(array3[num2] ?? (array3[num2] = new List<int>())).Add(pm.T[3 * i + (j + 1) % 3]);
				array[num].Add(pm.T[3 * i + (j + 2) % 3]);
				if (over[i])
				{
					array2[num] = true;
				}
			}
		}
		List<Vector3> list = new List<Vector3>();
		int v;
		for (v = 0; v < pm.V.Length; v++)
		{
			if (array2[v] || array[v] == null || pm.V[v].Z <= zFloor + tol)
			{
				continue;
			}
			float z = pm.V[v].Z;
			float num3 = 0.3f * tol;
			bool flag = true;
			foreach (int item in array[v])
			{
				if (pm.V[item].Z <= z + num3)
				{
					flag = false;
					break;
				}
				foreach (int item2 in array[item])
				{
					if (item2 != v && pm.V[item2].Z <= z + num3)
					{
						flag = false;
						break;
					}
				}
				if (!flag)
				{
					break;
				}
			}
			if (flag && list.All((Vector3 q) => Vector3.DistanceSquared(q, pm.V[v]) > tol * tol * 25f))
			{
				list.Add(pm.V[v]);
			}
		}
		return list;
	}

	private static void Shape(PartMesh pm, SupportRegion r)
	{
		double num = 0.0;
		double num2 = 0.0;
		double num3 = 0.0;
		foreach (int tri in r.Tris)
		{
			Vector3 vector = (pm.V[pm.T[3 * tri]] + pm.V[pm.T[3 * tri + 1]] + pm.V[pm.T[3 * tri + 2]]) / 3f;
			double num4 = (double)(pm.A[tri] * Math.Abs(pm.N[tri].Z)) + 1E-09;
			num += num4;
			num2 += num4 * (double)vector.X;
			num3 += num4 * (double)vector.Y;
		}
		Vector2 vector2 = new Vector2((float)(num2 / num), (float)(num3 / num));
		double num5 = 0.0;
		double num6 = 0.0;
		double num7 = 0.0;
		foreach (int tri2 in r.Tris)
		{
			Vector3 vector3 = (pm.V[pm.T[3 * tri2]] + pm.V[pm.T[3 * tri2 + 1]] + pm.V[pm.T[3 * tri2 + 2]]) / 3f;
			double num8 = (double)(pm.A[tri2] * Math.Abs(pm.N[tri2].Z)) + 1E-09;
			double num9 = vector3.X - vector2.X;
			double num10 = vector3.Y - vector2.Y;
			num5 += num8 * num9 * num9;
			num6 += num8 * num10 * num10;
			num7 += num8 * num9 * num10;
		}
		double num11 = 0.5 * Math.Atan2(2.0 * num7, num5 - num6);
		Vector2 vector4 = new Vector2((float)Math.Cos(num11), (float)Math.Sin(num11));
		Vector2 value = new Vector2(0f - vector4.Y, vector4.X);
		float num12 = float.MaxValue;
		float num13 = float.MinValue;
		float num14 = float.MaxValue;
		float num15 = float.MinValue;
		foreach (int tri3 in r.Tris)
		{
			for (int i = 0; i < 3; i++)
			{
				Vector3 vector5 = pm.V[pm.T[3 * tri3 + i]];
				Vector2 value2 = new Vector2(vector5.X, vector5.Y) - vector2;
				float val = Vector2.Dot(value2, vector4);
				float val2 = Vector2.Dot(value2, value);
				num12 = Math.Min(num12, val);
				num13 = Math.Max(num13, val);
				num14 = Math.Min(num14, val2);
				num15 = Math.Max(num15, val2);
			}
		}
		r.Center = vector2;
		r.Axis = vector4;
		r.Length = num13 - num12;
		r.Width = num15 - num14;
		int num16 = 2;
		List<Vector3> list = new List<Vector3>(num16);
		CollectionsMarshal.SetCount(list, num16);
		Span<Vector3> span = CollectionsMarshal.AsSpan(list);
		span[0] = new Vector3(vector2 + num12 * vector4, 0f);
		span[1] = new Vector3(vector2 + num13 * vector4, 0f);
		r.Path = list;
	}

	private static SupportColumns BuildColumns(PartMesh pm, List<SupportRegion> regions, SupportParams p)
	{
		using (Trace.Lib("EVEREST", $"soportes: trazado de rayos en paralelo ({Environment.ProcessorCount} hilos)"))
		{
			float h = (float)p.Resolution;
			Vector2 value = new Vector2(float.MaxValue);
			Vector2 value2 = new Vector2(float.MinValue);
			foreach (SupportRegion region in regions)
			{
				if (region.Tris.Count == 0)
				{
					value = Vector2.Min(value, region.Center);
					value2 = Vector2.Max(value2, region.Center);
					continue;
				}
				foreach (int tri in region.Tris)
				{
					for (int i = 0; i < 3; i++)
					{
						Vector3 vector = pm.V[pm.T[3 * tri + i]];
						value = Vector2.Min(value, new Vector2(vector.X, vector.Y));
						value2 = Vector2.Max(value2, new Vector2(vector.X, vector.Y));
					}
				}
			}
			SupportColumns cols = new SupportColumns
			{
				H = h
			};
			if (regions.Count == 0)
			{
				return cols;
			}
			float value3 = (float)Math.Max(p.ConeBase, 1.0) + 2f * h;
			value -= new Vector2(value3);
			value2 += new Vector2(value3);
			cols.X0 = MathF.Floor(value.X / h) * h;
			cols.Y0 = MathF.Floor(value.Y / h) * h;
			cols.Nx = (int)((value2.X - cols.X0) / h) + 1;
			cols.Ny = (int)((value2.Y - cols.Y0) / h) + 1;
			if ((long)cols.Nx * (long)cols.Ny > 40000000)
			{
				throw new ArgumentException("La zona de soportes es enorme para esta resolución: aumenta la resolución de soportes");
			}
			List<(int cell, float top, int region)>[] found = new List<(int, float, int)>[regions.Count];
			Parallel.For(0, regions.Count, (int ri) =>
			{
				SupportRegion supportRegion = regions[ri];
				List<(int, float, int)> list = (found[ri] = new List<(int, float, int)>());
				HashSet<int> hashSet = new HashSet<int>();
				if (supportRegion.Tris.Count == 0)
				{
					int num5 = (int)((supportRegion.Low.X - cols.X0) / h);
					int num6 = (int)((supportRegion.Low.Y - cols.Y0) / h);
					list.Add((num6 * cols.Nx + num5, supportRegion.Low.Z, supportRegion.Id));
				}
				else
				{
					foreach (int tri2 in supportRegion.Tris)
					{
						Vector3 vector4 = pm.V[pm.T[3 * tri2]];
						Vector3 vector5 = pm.V[pm.T[3 * tri2 + 1]];
						Vector3 vector6 = pm.V[pm.T[3 * tri2 + 2]];
						int val = (int)MathF.Floor((Math.Min(vector4.X, Math.Min(vector5.X, vector6.X)) - cols.X0) / h - 0.5f);
						int val2 = (int)MathF.Ceiling((Math.Max(vector4.X, Math.Max(vector5.X, vector6.X)) - cols.X0) / h - 0.5f);
						int val3 = (int)MathF.Floor((Math.Min(vector4.Y, Math.Min(vector5.Y, vector6.Y)) - cols.Y0) / h - 0.5f);
						int val4 = (int)MathF.Ceiling((Math.Max(vector4.Y, Math.Max(vector5.Y, vector6.Y)) - cols.Y0) / h - 0.5f);
						for (int j = Math.Max(0, val3); j <= Math.Min(cols.Ny - 1, val4); j++)
						{
							for (int k = Math.Max(0, val); k <= Math.Min(cols.Nx - 1, val2); k++)
							{
								float num7 = pm.ZAt(tri2, cols.X0 + ((float)k + 0.5f) * h, cols.Y0 + ((float)j + 0.5f) * h);
								if (!float.IsNaN(num7))
								{
									int num8 = j * cols.Nx + k;
									if (hashSet.Add(num8))
									{
										list.Add((num8, num7, supportRegion.Id));
									}
								}
							}
						}
					}
					if (list.Count == 0)
					{
						Vector2 value4 = new Vector2(supportRegion.Path[0].X, supportRegion.Path[0].Y);
						Vector2 value5 = new Vector2(supportRegion.Path[1].X, supportRegion.Path[1].Y);
						int num9 = Math.Max(1, (int)(Vector2.Distance(value4, value5) / h));
						for (int l = 0; l <= num9; l++)
						{
							Vector2 vector7 = Vector2.Lerp(value4, value5, (float)l / (float)num9);
							int num10 = (int)((vector7.X - cols.X0) / h);
							int num11 = (int)((vector7.Y - cols.Y0) / h);
							if (hashSet.Add(num11 * cols.Nx + num10))
							{
								list.Add((num11 * cols.Nx + num10, supportRegion.Low.Z + 0.5f * (MeanZ(pm, supportRegion) - supportRegion.Low.Z), supportRegion.Id));
							}
						}
					}
				}
			});
			List<(int cell, float b, float t, int region, bool part)> all = new List<(int, float, float, int, bool)>();
			object gate = new object();
			Parallel.ForEach(found, (List<(int cell, float top, int region)> list) =>
			{
				List<(int, float, float, int, bool)> list2 = new List<(int, float, float, int, bool)>();
				foreach (var item4 in list)
				{
					int item = item4.cell;
					float item2 = item4.top;
					int item3 = item4.region;
					float x = cols.X0 + ((float)(item % cols.Nx) + 0.5f) * h;
					float y = cols.Y0 + ((float)(item / cols.Nx) + 0.5f) * h;
					float num5 = pm.LandingBelow(x, y, item2);
					bool flag = num5 > 0.01f;
					float num6 = (flag ? num5 : 0f);
					if ((!flag || !p.OnlyPlate) && !((double)(item2 - num6) < p.MinHeight))
					{
						list2.Add((item, num6, item2, item3, flag));
					}
				}
				lock (gate)
				{
					all.AddRange(list2);
				}
			});
			all.Sort(((int cell, float b, float t, int region, bool part) a, (int cell, float b, float t, int region, bool part) b) => (a.cell == b.cell) ? a.b.CompareTo(b.b) : a.cell.CompareTo(b.cell));
			cols.Start = new int[cols.Nx * cols.Ny + 1];
			cols.Bottom = new float[all.Count];
			cols.Top = new float[all.Count];
			cols.OnPart = new bool[all.Count];
			cols.Region = new int[all.Count];
			Vector3 vector2 = new Vector3(float.MaxValue);
			Vector3 vector3 = new Vector3(float.MinValue);
			for (int num = 0; num < all.Count; num++)
			{
				(int, float, float, int, bool) tuple = all[num];
				cols.Start[tuple.Item1 + 1]++;
				cols.Bottom[num] = tuple.Item2;
				cols.Top[num] = tuple.Item3;
				cols.OnPart[num] = tuple.Item5;
				cols.Region[num] = tuple.Item4;
				float num2 = cols.X0 + (float)(tuple.Item1 % cols.Nx) * h;
				float num3 = cols.Y0 + (float)(tuple.Item1 / cols.Nx) * h;
				vector2 = Vector3.Min(vector2, new Vector3(num2, num3, tuple.Item2));
				vector3 = Vector3.Max(vector3, new Vector3(num2 + h, num3 + h, tuple.Item3));
			}
			for (int num4 = 0; num4 < cols.Nx * cols.Ny; num4++)
			{
				cols.Start[num4 + 1] += cols.Start[num4];
			}
			SupportColumns supportColumns = cols;
			SupportColumns supportColumns2 = cols;
			if (all.Count <= 0)
			{
				Vector3 zero = Vector3.Zero;
				Vector3 zero2 = Vector3.Zero;
				supportColumns.Min = zero;
				supportColumns2.Max = zero2;
			}
			else
			{
				Vector3 zero2 = vector2;
				Vector3 zero = vector3;
				supportColumns.Min = zero2;
				supportColumns2.Max = zero;
			}
			return cols;
		}
	}

	private static float MeanZ(PartMesh pm, SupportRegion r)
	{
		double num = 0.0;
		int num2 = 0;
		foreach (int tri in r.Tris)
		{
			for (int i = 0; i < 3; i++)
			{
				num += (double)pm.V[pm.T[3 * tri + i]].Z;
				num2++;
			}
		}
		if (num2 <= 0)
		{
			return r.Low.Z;
		}
		return (float)(num / (double)num2);
	}

	private static float Tooth(float a, SupportParams p)
	{
		float num = (float)p.ToothBase;
		float num2 = (float)p.ToothTop;
		float num3 = (float)(p.ToothBase + p.ToothGap);
		float num4 = a - num3 * MathF.Floor(a / num3);
		if (num4 > num)
		{
			return 0f;
		}
		float num5 = MathF.Abs(num4 - num / 2f);
		if (num5 <= num2 / 2f)
		{
			return 1f;
		}
		return Math.Clamp(1f - (num5 - num2 / 2f) / Math.Max(num / 2f - num2 / 2f, 0.0001f), 0f, 1f);
	}

	private static float[] Column(SupportColumns cols, int k, float a, SupportParams p, bool teeth = true)
	{
		float num = (float)p.Penetration;
		float num2 = (float)p.ToothHeight;
		float num3 = ((teeth && num2 > 0f) ? Tooth(a, p) : 1f);
		float num4 = cols.Top[k] + num - num2 * (1f - num3);
		float num5 = cols.Bottom[k];
		if (cols.OnPart[k])
		{
			num5 = (((p.BottomTeeth && num2 > 0f) & teeth) ? (num5 - num + num2 * (1f - num3)) : (num5 - num));
		}
		if (num4 - num5 < 0.02f)
		{
			return Array.Empty<float>();
		}
		if (!(p.PerfWidth > 0.0) || !(p.PerfHeight > 0.0))
		{
			return new float[2] { num5, num4 };
		}
		float num6 = (float)p.PerfHeight;
		float num7 = (float)p.PerfWidth;
		float num8 = cols.Bottom[k] + (cols.OnPart[k] ? num2 : 0f) + num6;
		float num9 = cols.Top[k] - num2 - num6;
		List<float> list = new List<float> { num5 };
		for (float num10 = num8; num10 + num6 <= num9; num10 += 2f * num6)
		{
			float num11 = ((((int)MathF.Round((num10 - num8) / (2f * num6)) & 1) == 1) ? num7 : 0f);
			if (a + num11 - 2f * num7 * MathF.Floor((a + num11) / (2f * num7)) < num7)
			{
				list.Add(num10);
				list.Add(num10 + num6);
			}
		}
		list.Add(num4);
		return list.ToArray();
	}

	private static bool Fragment(float a, SupportParams p)
	{
		if (p.FragInterval <= 0.0 || p.FragGap <= 0.0)
		{
			return false;
		}
		float num = (float)p.FragInterval;
		return (double)(a - num * MathF.Floor(a / num)) < p.FragGap;
	}

	private static void Line(SupportColumns cols, SupportRegion r, Vector2 o, Vector2 dir, float a0, float a1, SupportParams p, List<SupportWall> walls, int reach, bool teeth = true)
	{
		float num = (float)Math.Min(p.Resolution / 2.0, Math.Max(p.ToothTop / 2.0, 0.02));
		List<Vector2> pts = new List<Vector2>();
		List<float[]> zs = new List<float[]>();
		for (float num2 = a0; num2 <= a1; num2 += num)
		{
			Vector2 item = o + num2 * dir;
			int num3 = cols.Of(item.X, item.Y, r.Id, reach);
			float[] array = ((num3 >= 0 && !Fragment(num2, p)) ? Column(cols, num3, num2, p, teeth) : Array.Empty<float>());
			if (array.Length == 0)
			{
				Flush();
				continue;
			}
			pts.Add(item);
			zs.Add(array);
		}
		Flush();
		void Flush()
		{
			if (pts.Count >= 2)
			{
				walls.Add(new SupportWall
				{
					Region = r.Id,
					P = pts.ToArray(),
					Z = zs.ToArray(),
					Straight = true
				});
			}
			pts.Clear();
			zs.Clear();
		}
	}

	private static void BlockWalls(SupportColumns cols, SupportRegion r, SupportParams p, List<SupportWall> walls)
	{
		double num = p.HatchAngle * Math.PI / 180.0;
		Vector2 vector = new Vector2((float)Math.Cos(num), (float)Math.Sin(num));
		Vector2 vector2 = new Vector2(0f - vector.Y, vector.X);
		float num2 = float.MaxValue;
		float num3 = float.MinValue;
		float num4 = float.MaxValue;
		float num5 = float.MinValue;
		bool flag = false;
		for (int i = 0; i < cols.Nx * cols.Ny; i++)
		{
			for (int j = cols.Start[i]; j < cols.Start[i + 1]; j++)
			{
				if (cols.Region[j] == r.Id)
				{
					Vector2 value = new Vector2(cols.X0 + ((float)(i % cols.Nx) + 0.5f) * cols.H, cols.Y0 + ((float)(i / cols.Nx) + 0.5f) * cols.H);
					float val = Vector2.Dot(value, vector2);
					float val2 = Vector2.Dot(value, vector);
					num2 = Math.Min(num2, val);
					num3 = Math.Max(num3, val);
					num4 = Math.Min(num4, val2);
					num5 = Math.Max(num5, val2);
					flag = true;
				}
			}
		}
		if (flag)
		{
			float num6 = (float)p.SpacingX;
			float num7 = (float)p.SpacingY;
			for (float num8 = MathF.Ceiling(num2 / num6) * num6; num8 <= num3; num8 += num6)
			{
				Line(cols, r, num8 * vector2, vector, num4 - cols.H, num5 + cols.H, p, walls, 0);
			}
			for (float num9 = MathF.Ceiling(num4 / num7) * num7; num9 <= num5; num9 += num7)
			{
				Line(cols, r, num9 * vector, vector2, num2 - cols.H, num3 + cols.H, p, walls, 0);
			}
			if (!walls.Any((SupportWall w) => w.Region == r.Id))
			{
				MiddleWall(cols, r, p, walls);
			}
			if (p.Border)
			{
				BorderWalls(cols, r, p, walls);
			}
		}
	}

	private static void MiddleWall(SupportColumns cols, SupportRegion r, SupportParams p, List<SupportWall> walls)
	{
		if (r.Path.Count >= 2)
		{
			Vector2 vector = new Vector2(r.Path[0].X, r.Path[0].Y);
			Vector2 vector2 = new Vector2(r.Path[1].X, r.Path[1].Y);
			float num = Vector2.Distance(vector, vector2);
			if (!(num < 0.001f))
			{
				Vector2 vector3 = (vector2 - vector) / num;
				float num2 = Vector2.Dot(vector, vector3);
				Line(cols, r, vector - num2 * vector3, vector3, num2 - cols.H, num2 + num + cols.H, p, walls, 2);
			}
		}
	}

	private static void LineWall(SupportColumns cols, PartMesh pm, SupportRegion r, SupportParams p, List<SupportWall> walls)
	{
		MiddleWall(cols, r, p, walls);
	}

	private static void BorderWalls(SupportColumns cols, SupportRegion r, SupportParams p, List<SupportWall> walls)
	{
		float[] array = new float[cols.Nx * cols.Ny];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = 0.5f;
			for (int j = cols.Start[i]; j < cols.Start[i + 1]; j++)
			{
				if (cols.Region[j] == r.Id)
				{
					array[i] = -0.5f;
					break;
				}
			}
		}
		List<float[]> list = MarchingSquares.Contours(array, cols.Nx, cols.Ny, -0.25f, cols.X0 + cols.H / 2f, cols.Y0 + cols.H / 2f, cols.H);
		float num = (float)Math.Min(p.Resolution / 2.0, Math.Max(p.ToothTop / 2.0, 0.02));
		foreach (float[] item2 in list)
		{
			List<Vector2> list2 = new List<Vector2>();
			List<float[]> list3 = new List<float[]>();
			float num2 = 0f;
			for (int k = 0; k + 3 < item2.Length; k += 2)
			{
				Vector2 value = new Vector2(item2[k], item2[k + 1]);
				Vector2 value2 = new Vector2(item2[k + 2], item2[k + 3]);
				float num3 = Vector2.Distance(value, value2);
				for (float num4 = 0f; num4 < num3; num4 += num)
				{
					Vector2 item = Vector2.Lerp(value, value2, num4 / num3);
					int num5 = cols.Of(item.X, item.Y, r.Id, 1);
					float[] array2 = ((num5 >= 0) ? Column(cols, num5, num2 + num4, p) : Array.Empty<float>());
					if (array2.Length == 0)
					{
						if (list2.Count >= 2)
						{
							walls.Add(new SupportWall
							{
								Region = r.Id,
								P = list2.ToArray(),
								Z = list3.ToArray()
							});
						}
						list2 = new List<Vector2>();
						list3 = new List<float[]>();
					}
					else
					{
						list2.Add(item);
						list3.Add(array2);
					}
				}
				num2 += num3;
			}
			if (list2.Count >= 2)
			{
				walls.Add(new SupportWall
				{
					Region = r.Id,
					P = list2.ToArray(),
					Z = list3.ToArray()
				});
			}
		}
	}

	private static void MakeCones(SupportColumns cols, PartMesh pm, SupportRegion r, SupportParams p, List<SupportCone> cones)
	{
		float pen = (float)p.Penetration;
		float rt = (float)p.ConeTop / 2f;
		float rb = (float)p.ConeBase / 2f;
		if (r.Kind == "superficie")
		{
			float num = (float)p.ConeSpacing;
			int count = cones.Count;
			for (int i = 0; i < cols.Nx * cols.Ny; i++)
			{
				for (int j = cols.Start[i]; j < cols.Start[i + 1]; j++)
				{
					if (cols.Region[j] == r.Id)
					{
						float num2 = cols.X0 + ((float)(i % cols.Nx) + 0.5f) * cols.H;
						float num3 = cols.Y0 + ((float)(i / cols.Nx) + 0.5f) * cols.H;
						float num4 = (MathF.Floor(num2 / num) + 0.5f) * num;
						float num5 = (MathF.Floor(num3 / num) + 0.5f) * num;
						if (MathF.Abs(num2 - num4) <= cols.H / 2f && MathF.Abs(num3 - num5) <= cols.H / 2f)
						{
							Add(new Vector2(num4, num5), j);
						}
					}
				}
			}
			if (cones.Count > count)
			{
				return;
			}
		}
		Vector2 c = ((r.Kind == "punto") ? new Vector2(r.Low.X, r.Low.Y) : r.Center);
		Add(c, cols.Of(c.X, c.Y, r.Id, 3));
		void Add(Vector2 c2, int k)
		{
			if (k >= 0)
			{
				bool flag = cols.OnPart[k];
				cones.Add(new SupportCone(r.Id, c2, cols.Bottom[k] - (flag ? pen : 0f), cols.Top[k] + pen, flag ? rt : rb, rt, flag ? rb : 0f));
			}
		}
	}

	public (List<Vector3> v, List<int> region) ViewMesh(Library lib)
	{
		List<Vector3> v = new List<Vector3>();
		List<int> g = new List<int>();
		foreach (SupportWall wall in Walls)
		{
			for (int i = 0; i + 1 < wall.P.Length; i++)
			{
				float[] array = wall.Z[i];
				float[] array2 = wall.Z[i + 1];
				bool flag = array.Length == array2.Length;
				for (int j = 0; j + 1 < array.Length; j += 2)
				{
					float num = array[j];
					float num2 = array[j + 1];
					float z = (flag ? array2[j] : num);
					float z2 = (flag ? array2[j + 1] : num2);
					Vector3 a = new Vector3(wall.P[i], num);
					Vector3 c = new Vector3(wall.P[i], num2);
					Vector3 b = new Vector3(wall.P[i + 1], z);
					Vector3 vector = new Vector3(wall.P[i + 1], z2);
					Tri(a, b, vector, wall.Region);
					Tri(a, vector, c, wall.Region);
				}
			}
		}
		foreach (SupportCone cone in Cones)
		{
			Frustum(cone, 14, Tri);
		}
		foreach (SupportBranch branch in Branches)
		{
			Bar(branch, 12, Tri);
		}
		Solid solid = Solid;
		if (solid != null)
		{
			using Mesh mesh = solid.Voxels.PkMesh();
			for (int k = 0; k < mesh.nTriangleCount(); k++)
			{
				mesh.GetTriangle(k, out var vecA, out var vecB, out var vecC);
				int num3 = Columns.Find((vecA.X + vecB.X + vecC.X) / 3f, (vecA.Y + vecB.Y + vecC.Y) / 3f, (vecA.Z + vecB.Z + vecC.Z) / 3f, (float)Params.Penetration + 0.5f);
				Tri(vecA, vecB, vecC, (num3 >= 0) ? Columns.Region[num3] : 0);
			}
		}
		return (v: v, region: g);
		void Tri(Vector3 item, Vector3 item2, Vector3 item3, int r)
		{
			v.Add(item);
			v.Add(item2);
			v.Add(item3);
			g.Add(r);
		}
	}

	private static float Frustum(float h, float a, float b)
	{
		return (float)Math.PI * h / 3f * (a * a + a * b + b * b);
	}

	private static void Bar(SupportBranch b, int n, Action<Vector3, Vector3, Vector3, int> tri)
	{
		for (int i = 0; i < n; i++)
		{
			double num = Math.PI * 2.0 * (double)i / (double)n;
			double num2 = Math.PI * 2.0 * (double)(i + 1) / (double)n;
			Vector3 vector = new Vector3((float)Math.Cos(num), (float)Math.Sin(num), 0f);
			Vector3 vector2 = new Vector3((float)Math.Cos(num2), (float)Math.Sin(num2), 0f);
			Vector3 vector3 = b.A + b.RA * vector;
			Vector3 arg = b.A + b.RA * vector2;
			Vector3 vector4 = b.B + b.RB * vector;
			Vector3 vector5 = b.B + b.RB * vector2;
			tri(vector3, arg, vector5, b.Region);
			tri(vector3, vector5, vector4, b.Region);
			tri(b.A, arg, vector3, b.Region);
			tri(b.B, vector4, vector5, b.Region);
		}
	}

	private static void Frustum(SupportCone c, int n, Action<Vector3, Vector3, Vector3, int> tri)
	{
		(float, float)[] array = ((!(c.RMid > 0f)) ? new (float, float)[2]
		{
			(c.Z0, c.RBottom),
			(c.Z1, c.RTop)
		} : new (float, float)[3]
		{
			(c.Z0, c.RBottom),
			((c.Z0 + c.Z1) / 2f, c.RMid),
			(c.Z1, c.RTop)
		});
		for (int i = 0; i < n; i++)
		{
			double num = Math.PI * 2.0 * (double)i / (double)n;
			double num2 = Math.PI * 2.0 * (double)(i + 1) / (double)n;
			Vector2 vector = new Vector2((float)Math.Cos(num), (float)Math.Sin(num));
			Vector2 vector2 = new Vector2((float)Math.Cos(num2), (float)Math.Sin(num2));
			for (int j = 0; j + 1 < array.Length; j++)
			{
				(float, float) tuple = array[j];
				float item = tuple.Item1;
				float item2 = tuple.Item2;
				(float, float) tuple2 = array[j + 1];
				float item3 = tuple2.Item1;
				float item4 = tuple2.Item2;
				Vector3 arg = new Vector3(c.C + item2 * vector, item);
				Vector3 arg2 = new Vector3(c.C + item2 * vector2, item);
				Vector3 arg3 = new Vector3(c.C + item4 * vector, item3);
				Vector3 vector3 = new Vector3(c.C + item4 * vector2, item3);
				tri(arg, arg2, vector3, c.Region);
				tri(arg, vector3, arg3, c.Region);
			}
			tri(new Vector3(c.C, c.Z0), new Vector3(c.C + c.RBottom * vector2, c.Z0), new Vector3(c.C + c.RBottom * vector, c.Z0), c.Region);
			tri(new Vector3(c.C, c.Z1), new Vector3(c.C + c.RTop * vector, c.Z1), new Vector3(c.C + c.RTop * vector2, c.Z1), c.Region);
		}
	}

	public List<Vector3> ExportTriangles()
	{
		List<Vector3> v = new List<Vector3>();
		float t = (float)Params.WallThickness / 2f;
		foreach (SupportWall wall in Walls)
		{
			int num = 0;
			while (num + 1 < wall.P.Length)
			{
				int i;
				for (i = num + 1; i + 1 < wall.P.Length; i++)
				{
					if (!wall.Straight)
					{
						break;
					}
					if (!Same(wall.Z[i], wall.Z[num]))
					{
						break;
					}
				}
				float[] array = wall.Z[num];
				for (int j = 0; j + 1 < array.Length; j += 2)
				{
					Box(wall.P[num], wall.P[i], array[j], array[j + 1]);
				}
				num = i;
			}
		}
		foreach (SupportCone cone in Cones)
		{
			Frustum(cone, 16, (Vector3 a, Vector3 b, Vector3 cc, int _) =>
			{
				Tri(a, b, cc);
			});
		}
		foreach (SupportBranch branch in Branches)
		{
			Bar(branch, 16, (Vector3 a, Vector3 b, Vector3 cc, int _) =>
			{
				Tri(a, b, cc);
			});
		}
		Solid solid = Solid;
		if (solid != null)
		{
			using Mesh mesh = solid.Voxels.PkMesh();
			for (int num2 = 0; num2 < mesh.nTriangleCount(); num2++)
			{
				mesh.GetTriangle(num2, out var vecA, out var vecB, out var vecC);
				Tri(vecA, vecB, vecC);
			}
		}
		return v;
		void Box(Vector2 p0, Vector2 p1, float z0, float z1)
		{
			Vector2 vector = p1 - p0;
			float num3 = vector.Length();
			if (!(num3 < 1E-06f) && !(z1 - z0 < 0.0001f))
			{
				Vector2 vector2 = new Vector2(0f - vector.Y, vector.X) / num3 * t;
				Vector2 p2 = p0 - vector2;
				Vector2 p3 = p1 - vector2;
				Vector2 p4 = p1 + vector2;
				Vector2 p5 = p0 + vector2;
				Vector3[] array2 = new Vector3[8]
				{
					C(p2, z0),
					C(p3, z0),
					C(p4, z0),
					C(p5, z0),
					C(p2, z1),
					C(p3, z1),
					C(p4, z1),
					C(p5, z1)
				};
				int[][] array3 = new int[12][]
				{
					new int[3] { 0, 2, 1 },
					new int[3] { 0, 3, 2 },
					new int[3] { 4, 5, 6 },
					new int[3] { 4, 6, 7 },
					new int[3] { 0, 1, 5 },
					new int[3] { 0, 5, 4 },
					new int[3] { 1, 2, 6 },
					new int[3] { 1, 6, 5 },
					new int[3] { 2, 3, 7 },
					new int[3] { 2, 7, 6 },
					new int[3] { 3, 0, 4 },
					new int[3] { 3, 4, 7 }
				};
				foreach (int[] array4 in array3)
				{
					Tri(array2[array4[0]], array2[array4[1]], array2[array4[2]]);
				}
			}
		}
		static Vector3 C(Vector2 p, float z)
		{
			return new Vector3(p, z);
		}
		void Tri(Vector3 a, Vector3 b, Vector3 c)
		{
			v.Add(a);
			v.Add(b);
			v.Add(c);
		}
	}

	private static bool Same(float[] a, float[] b)
	{
		if (a.Length != b.Length)
		{
			return false;
		}
		for (int i = 0; i < a.Length; i++)
		{
			if (MathF.Abs(a[i] - b[i]) > 0.0001f)
			{
				return false;
			}
		}
		return true;
	}

	public double Volume()
	{
		double num = 0.0;
		double wallThickness = Params.WallThickness;
		foreach (SupportWall wall in Walls)
		{
			for (int i = 0; i + 1 < wall.P.Length; i++)
			{
				double num2 = Vector2.Distance(wall.P[i], wall.P[i + 1]);
				double num3 = 0.0;
				for (int j = 0; j + 1 < wall.Z[i].Length; j += 2)
				{
					num3 += (double)(wall.Z[i][j + 1] - wall.Z[i][j]);
				}
				num += num2 * num3 * wallThickness;
			}
		}
		foreach (SupportCone cone in Cones)
		{
			num += (double)((cone.RMid > 0f) ? (Frustum((cone.Z1 - cone.Z0) / 2f, cone.RBottom, cone.RMid) + Frustum((cone.Z1 - cone.Z0) / 2f, cone.RMid, cone.RTop)) : Frustum(cone.Z1 - cone.Z0, cone.RBottom, cone.RTop));
		}
		foreach (SupportBranch branch in Branches)
		{
			num += (double)Frustum(branch.B.Z - branch.A.Z, branch.RA, branch.RB);
		}
		Solid solid = Solid;
		if (solid != null)
		{
			num += solid.VolumeMm3;
		}
		return num;
	}

	public void Layer(float z, List<float> lines, List<float[]> contours)
	{
		foreach (SupportWall wall in Walls)
		{
			int num = -1;
			for (int i = 0; i <= wall.P.Length; i++)
			{
				int num2;
				if (i < wall.P.Length)
				{
					num2 = (Has(wall.Z[i], z) ? 1 : 0);
					if (num2 != 0 && num < 0)
					{
						num = i;
					}
				}
				else
				{
					num2 = 0;
				}
				if (num2 != 0 || num < 0)
				{
					continue;
				}
				int num3 = i - 1;
				if (num3 > num)
				{
					if (wall.Straight)
					{
						lines.Add(wall.P[num].X);
						lines.Add(wall.P[num].Y);
						lines.Add(wall.P[num3].X);
						lines.Add(wall.P[num3].Y);
					}
					else
					{
						for (int j = num; j < num3; j++)
						{
							lines.Add(wall.P[j].X);
							lines.Add(wall.P[j].Y);
							lines.Add(wall.P[j + 1].X);
							lines.Add(wall.P[j + 1].Y);
						}
					}
				}
				num = -1;
			}
		}
		foreach (SupportCone cone in Cones)
		{
			if (!(z < cone.Z0) && !(z > cone.Z1))
			{
				float num4 = cone.RadiusAt(z);
				float[] array = new float[34];
				for (int k = 0; k <= 16; k++)
				{
					double num5 = Math.PI * 2.0 * (double)k / 16.0;
					array[2 * k] = cone.C.X + num4 * (float)Math.Cos(num5);
					array[2 * k + 1] = cone.C.Y + num4 * (float)Math.Sin(num5);
				}
				contours.Add(array);
			}
		}
		if (Branches.Count > 0)
		{
			TreeLayer(z, contours);
		}
	}

	private void TreeLayer(float z, List<float[]> contours)
	{
		List<(Vector2 p, float r)> c = new List<(Vector2, float)>();
		foreach (SupportBranch branch in Branches)
		{
			if (z >= branch.A.Z && z < branch.B.Z)
			{
				c.Add((branch.At(z), branch.RadiusAt(z)));
			}
		}
		int[] group = Enumerable.Range(0, c.Count).ToArray();
		int[] array = (from i in Enumerable.Range(0, c.Count)
			orderby c[i].p.X
			select i).ToArray();
		float num = ((c.Count > 0) ? c.Max(((Vector2 p, float r) q) => q.r) : 0f);
		for (int num2 = 0; num2 < array.Length; num2++)
		{
			for (int num3 = num2 + 1; num3 < array.Length && c[array[num3]].p.X - c[array[num2]].p.X <= 2f * num; num3++)
			{
				if (Vector2.Distance(c[array[num2]].p, c[array[num3]].p) < c[array[num2]].r + c[array[num3]].r)
				{
					group[Root(array[num2])] = Root(array[num3]);
				}
			}
		}
		foreach (IGrouping<int, int> item5 in Enumerable.Range(0, c.Count).GroupBy(Root))
		{
			List<(Vector2, float)> list = item5.Select((int i) => c[i]).ToList();
			if (list.Count == 1)
			{
				(Vector2, float) tuple = list[0];
				Vector2 item = tuple.Item1;
				float item2 = tuple.Item2;
				int num4 = ((item2 > 1f) ? 32 : 16);
				float[] array2 = new float[2 * num4 + 2];
				for (int num5 = 0; num5 <= num4; num5++)
				{
					double num6 = Math.PI * 2.0 * (double)num5 / (double)num4;
					array2[2 * num5] = item.X + item2 * (float)Math.Cos(num6);
					array2[2 * num5 + 1] = item.Y + item2 * (float)Math.Sin(num6);
				}
				contours.Add(array2);
				continue;
			}
			float num7 = list.Min(((Vector2 p, float r) q) => q.p.X - q.r) - 0.16f;
			float num8 = list.Max(((Vector2 p, float r) q) => q.p.X + q.r) + 0.16f;
			float num9 = list.Min(((Vector2 p, float r) q) => q.p.Y - q.r) - 0.16f;
			float num10 = list.Max(((Vector2 p, float r) q) => q.p.Y + q.r) + 0.16f;
			int num11 = (int)((num8 - num7) / 0.08f) + 1;
			int num12 = (int)((num10 - num9) / 0.08f) + 1;
			float[] array3 = new float[num11 * num12];
			for (int num13 = 0; num13 < num12; num13++)
			{
				for (int num14 = 0; num14 < num11; num14++)
				{
					Vector2 value = new Vector2(num7 + (float)num14 * 0.08f, num9 + (float)num13 * 0.08f);
					float num15 = float.MaxValue;
					foreach (var item6 in list)
					{
						Vector2 item3 = item6.Item1;
						float item4 = item6.Item2;
						num15 = Math.Min(num15, Vector2.Distance(value, item3) - item4);
					}
					array3[num13 * num11 + num14] = num15;
				}
			}
			contours.AddRange(MarchingSquares.Contours(array3, num11, num12, 0f, num7, num9, 0.08f));
		}
		int Root(int a)
		{
			while (group[a] != a)
			{
				a = (group[a] = group[group[a]]);
			}
			return a;
		}
	}

	private static bool Has(float[] z, float h)
	{
		for (int i = 0; i + 1 < z.Length; i += 2)
		{
			if (h >= z[i] && h <= z[i + 1])
			{
				return true;
			}
		}
		return false;
	}
}


public sealed class SupportsNode : NodeType
{
	private static readonly ParamOption[] SurfaceTypes = new ParamOption[5]
	{
		new ParamOption("bloque", "Bloque"),
		new ParamOption("conos", "Conos"),
		new ParamOption("arbol", "Árbol"),
		new ParamOption("macizo", "Macizo"),
		new ParamOption("ninguno", "Ninguno")
	};

    public override string Id => "proc.supports";

    public override string Label => "Soportes";

    public override string Category => "Preparación";

    public override string DefaultGroup => "fabricacion";

	public override string Description => "Soportes como en Magics o 3DXpert. Detecta las regiones que necesitan soporte (superficies, líneas estrechas y puntos bajos) y da a cada una su tipo: bloque (paredes finas en rejilla que siguen la cara de abajo, con dientes, fragmentación, perforaciones y borde), línea, conos, árbol (ramas que rodean la pieza, se juntan y llegan a la placa en pocos troncos: menos material y menos marcas) o macizo. Haz clic en una región en el visor para cambiarle el tipo. En la máquina las paredes son pasadas sueltas del láser. Ejemplo: bloque a 1 mm, dientes de 0,8 mm con punta de 0,2.";

	public override IReadOnlyList<ParamDef> Params
	{
		get
		{
			ParamDef[] array = new ParamDef[32];
			array[0] = new ParamDef("angle", "Ángulo crítico", ParamKind.Angle, 0.0, 0.0, 89.0, "0 = el de la máquina. Se soporta lo que mira hacia abajo con menos inclinación (desde la placa)");
			IReadOnlyList<ParamOption> surfaceTypes = SurfaceTypes;
			array[1] = new ParamDef("type", "Tipo en superficies", ParamKind.Text, 0.0, null, null, "Tipo de las regiones grandes. Las estrechas llevan una pared (línea) y las pequeñas o los puntos bajos, un cono; con «Árbol», todas van en árbol", "bloque", surfaceTypes);
			array[2] = new ParamDef("regions", "Tipo por región", ParamKind.Text, 0.0, null, null, "Cambia regiones sueltas: «3=conos; 5=ninguno». Tipos: bloque, linea, conos, arbol, macizo, ninguno. Más cómodo: clic en la región en el visor", "");
			array[3] = new ParamDef("only_plate", "Solo hasta la placa", ParamKind.Bool, 0.0, null, null, "Sí: se descartan los soportes que caerían sobre la pieza");
			array[4] = new ParamDef("spacing_x", "Rayado: separación 1", ParamKind.Length, 1.0, 0.2, 20.0, "mm entre paredes de la primera familia");
			array[5] = new ParamDef("spacing_y", "Rayado: separación 2", ParamKind.Length, 1.0, 0.2, 20.0, "mm entre paredes de la segunda familia (perpendicular)");
			array[6] = new ParamDef("hatch_angle", "Rayado: ángulo", ParamKind.Angle, 45.0, 0.0, 180.0, "Giro de la rejilla en planta. 45° evita paredes paralelas a la rasqueta");
			array[7] = new ParamDef("tooth_h", "Dientes: altura", ParamKind.Length, 0.8, 0.0, 10.0, "mm junto a la pieza donde la pared se rompe en dientes. 0 = sin dientes");
			array[8] = new ParamDef("tooth_top", "Dientes: largo arriba", ParamKind.Length, 0.2, 0.02, 5.0, "mm de contacto de cada diente con la pieza. Menos: se quita mejor pero sujeta menos");
			array[9] = new ParamDef("tooth_base", "Dientes: largo de la base", ParamKind.Length, 0.8, 0.05, 10.0);
			array[10] = new ParamDef("tooth_gap", "Dientes: hueco entre bases", ParamKind.Length, 0.2, 0.0, 10.0);
			array[11] = new ParamDef("penetration", "Penetración", ParamKind.Length, 0.1, 0.0, 2.0, "mm que el soporte entra en la pieza para quedar unido");
			array[12] = new ParamDef("bottom_teeth", "Dientes también abajo", ParamKind.Bool, 1.0, null, null, "Dientes en el apoyo cuando el soporte nace de la propia pieza (deja menos marca)");
			array[13] = new ParamDef("frag", "Fragmentación: intervalo", ParamKind.Length, 6.0, 0.0, 100.0, "mm. El bloque se parte en trozos de este tamaño (se quitan mejor y se deforma menos). 0 = no");
			array[14] = new ParamDef("frag_gap", "Fragmentación: separación", ParamKind.Length, 0.6, 0.0, 10.0);
			array[15] = new ParamDef("perf_w", "Perforaciones: ancho", ParamKind.Length, 0.0, 0.0, 20.0, "mm. Ventanas en las paredes para sacar el polvo. 0 = sin perforar");
			array[16] = new ParamDef("perf_h", "Perforaciones: alto", ParamKind.Length, 1.0, 0.1, 20.0);
			array[17] = new ParamDef("border", "Borde", ParamKind.Bool, 1.0, null, null, "Pared por el contorno de cada región: rigidiza el bloque");
			array[18] = new ParamDef("cone_top", "Cono: diámetro arriba", ParamKind.Length, 0.4, 0.05, 10.0);
			array[19] = new ParamDef("cone_base", "Cono: diámetro abajo", ParamKind.Length, 1.4, 0.1, 20.0);
			array[20] = new ParamDef("cone_spacing", "Cono: separación", ParamKind.Length, 2.5, 0.3, 50.0, "mm entre conos cuando una superficie lleva conos");
			array[21] = new ParamDef("tree_spacing", "Árbol: separación de apoyos", ParamKind.Length, 3.0, 0.5, 50.0, "mm máximos entre puntos de contacto. Menos: sujeta mejor y deja más marcas. El contacto tiene el diámetro de «Cono: diámetro arriba»");
			array[22] = new ParamDef("tree_angle", "Árbol: inclinación máxima", ParamKind.Angle, 40.0, 5.0, 60.0, "Grados desde la vertical. Hasta unos 45° las ramas se autosoportan");
			array[23] = new ParamDef("tree_branch", "Árbol: diámetro de rama", ParamKind.Length, 1.2, 0.2, 10.0);
			array[24] = new ParamDef("tree_trunk", "Árbol: diámetro máximo del tronco", ParamKind.Length, 4.0, 0.4, 40.0, "Cuando dos ramas se juntan el tronco engorda lo justo para ser igual de resistente a flexión. Al llegar a este diámetro el tronco ya no admite más: a menor valor, más troncos y más finos");
			array[25] = new ParamDef("tree_clear", "Árbol: distancia a la pieza", ParamKind.Length, 0.8, 0.1, 20.0, "mm libres entre las ramas y la pieza, para que no se fundan con ella");
			array[26] = new ParamDef("wall_t", "Espesor de pared (STL)", ParamKind.Length, 0.2, 0.02, 3.0, "mm. Solo para exportar en STL/3MF; en CLI cada pared es una pasada");
			array[27] = new ParamDef("min_area", "Área mínima", ParamKind.Number, 0.2, 0.0, 100.0, "mm². Regiones menores se ignoran (se autosoportan)");
			array[28] = new ParamDef("point_area", "Área de punto", ParamKind.Number, 2.0, 0.0, 100.0, "mm². Regiones menores llevan un cono");
			array[29] = new ParamDef("line_width", "Ancho de línea", ParamKind.Length, 1.2, 0.0, 20.0, "mm. Regiones más estrechas llevan una sola pared");
			array[30] = new ParamDef("min_h", "Altura mínima", ParamKind.Length, 0.3, 0.0, 20.0, "mm. Huecos más bajos no llevan soporte");
			array[31] = new ParamDef("resolution", "Resolución", ParamKind.Length, 0.2, 0.05, 2.0, "mm de la rejilla con la que se sigue la cara de abajo. Más fino: más preciso y más lento");
			return Lista.De<ParamDef>(array);
		}
	}


    public override IReadOnlyList<PortDef> Inputs => [new("build", "Placa", PortTypes.Build)];

    public override IReadOnlyList<PortDef> Outputs => [new("build", "Placa con soportes", PortTypes.Build)];

	public static SupportParams Read(NodeInputs i, MachineProfile m)
	{
		return new SupportParams((i.P("angle") > 0.0) ? i.P("angle") : m.CritAngleDeg, i.P("only_plate") >= 0.5, i.P("min_area"), i.P("point_area"), i.P("line_width"), i.P("min_h"), i.P("resolution"), (i.T("type") == "") ? "bloque" : i.T("type"), i.P("spacing_x"), i.P("spacing_y"), i.P("hatch_angle"), i.P("tooth_h"), i.P("tooth_top"), i.P("tooth_base"), i.P("tooth_gap"), i.P("penetration"), i.P("bottom_teeth") >= 0.5, i.P("frag"), i.P("frag_gap"), i.P("perf_w"), i.P("perf_h"), i.P("border") >= 0.5, i.P("cone_top"), i.P("cone_base"), i.P("cone_spacing"), i.P("wall_t"), i.T("regions"), i.P("tree_spacing"), i.P("tree_angle"), i.P("tree_branch"), i.P("tree_trunk"), i.P("tree_clear"));
	}

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		BuildPlate buildPlate = i.Port<BuildPlate>("build");
		SupportParams supportParams = Read(i, buildPlate.Machine);
		if (supportParams.ToothTop > supportParams.ToothBase)
		{
			throw new ArgumentException("El largo arriba del diente no puede ser mayor que su base");
		}
		SupportSet supportSet = SupportSet.Build(Prep.Lib(ctx), buildPlate.Parts, supportParams);
		NodeOutputs nodeOutputs = new NodeOutputs();
		nodeOutputs.Values["build"] = buildPlate.With(supportSet);
		Metrics(nodeOutputs, supportSet);
		return nodeOutputs;
	}

	public static void Metrics(NodeOutputs o, SupportSet set)
	{
		SupportColumns c = set.Columns;
		double num = c.H * c.H;
		double num2 = 0.0;
		double num3 = 0.0;
		double num4 = 0.0;
		for (int i = 0; i < c.Count; i++)
		{
			num2 += (double)(c.Top[i] - c.Bottom[i]) * num;
			num3 += num;
			if (c.OnPart[i] && set.Regions[c.Region[i]].Type != "arbol")
			{
				num4 += num;
			}
		}
		List<SupportRegion> source = set.Regions.Where((SupportRegion r) => r.Cells > 0).ToList();
		o.Metrics["support_regions"] = Enumerable.Count(source, (SupportRegion r) => r.Type != "ninguno");
		o.Metrics["support_surfaces"] = Enumerable.Count(source, (SupportRegion r) => r.Kind == "superficie");
		o.Metrics["support_lines"] = Enumerable.Count(source, (SupportRegion r) => r.Kind == "linea");
		o.Metrics["support_points"] = Enumerable.Count(source, (SupportRegion r) => r.Kind == "punto");
		o.Metrics["support_contact_mm2"] = Math.Round(num3, 1);
		o.Metrics["support_region_mm3"] = Math.Round(num2, 1);
		o.Metrics["support_volume_mm3"] = Math.Round(set.Volume(), 1);
		o.Metrics["support_walls"] = set.Walls.Count;
		o.Metrics["support_cones"] = set.Cones.Count;
		if (set.Regions.Any((SupportRegion r) => r.Type == "arbol"))
		{
			HashSet<int> trees = (from r in set.Regions
				where r.Type == "arbol"
				select r.Id).ToHashSet();
			List<SupportCone> source2 = set.Cones.Where((SupportCone q) => trees.Contains(q.Region)).ToList();
			o.Metrics["tree_trunks"] = (from b in set.Branches
				where b.A.Z <= 0.0001f
				select (MathF.Round(b.A.X, 2), MathF.Round(b.A.Y, 2))).Distinct().Count();
			o.Metrics["tree_branches"] = set.Branches.Count;
			o.Metrics["tree_on_part"] = Enumerable.Count(source2, (SupportCone q) => q.RMid > 0f);
			if (set.Unreached > 0)
			{
				o.Metrics["tree_without_support"] = set.Unreached;
			}
		}
		o.Metrics["support_on_part_pct"] = ((num3 > 0.0) ? Math.Round(100.0 * num4 / num3, 1) : 0.0);
		o.Metrics["support_max_height_mm"] = ((c.Count > 0) ? Math.Round(Enumerable.Range(0, c.Count).Max((int k) => c.Top[k] - c.Bottom[k]), 2) : 0.0);
	}
}

