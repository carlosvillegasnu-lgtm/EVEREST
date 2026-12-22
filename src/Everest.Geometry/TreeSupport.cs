using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Everest.Core;

namespace Everest.Geometry;

internal static class TreeSupport
{
	private sealed class Tip
	{
		public int Region;

		public Vector2 P;

		public float Top;

		public int Col;
	}

	private sealed class Node
	{
		public int Id;

		public int Region;

		public int Tips;

		public Vector2 P;

		public float R;

		public int Partner = -1;
	}

	public static void Build(SdfStack sdf, SupportColumns cols, List<SupportRegion> regions, SupportParams p, float zMaxPart, List<SupportBranch> branches, List<SupportCone> cones, out int unreached)
	{
		unreached = 0;
		Dictionary<int, SupportRegion> dictionary = regions.Where((SupportRegion r) => r.Type == "arbol").ToDictionary((SupportRegion r) => r.Id);
		if (dictionary.Count == 0 || cols.Count == 0)
		{
			return;
		}
		float rBr;
		float rMax;
		Vector2 lo;
		float h;
		int nx;
		int ny;
		int nz;
		float move;
		byte[][] dist;
		byte[][] free;
		Dictionary<int, (Vector3 top, float r, Vector2 step, float dr)> open;
		using (Trace.Lib("EVEREST", "soportes en árbol: camino libre hasta la placa y unión de ramas"))
		{
			List<Tip> list = Tips(cols, dictionary, (float)p.TreeSpacing);
			if (list.Count == 0)
			{
				return;
			}
			float num = (float)Math.Tan(p.TreeAngle * Math.PI / 180.0);
			float num2 = (float)p.ConeTop / 2f;
			rBr = Math.Max((float)p.TreeBranch / 2f, num2);
			rMax = Math.Max((float)p.TreeTrunk / 2f, rBr);
			float clear = (float)p.TreeClearance;
			float num3 = (float)p.Penetration;
			lo = new Vector2(Math.Min(cols.Min.X, sdf.X0), Math.Min(cols.Min.Y, sdf.Y0));
			Vector2 vector = new Vector2(Math.Max(cols.Max.X, sdf.X0 + (float)sdf.Nx * sdf.H), Math.Max(cols.Max.Y, sdf.Y0 + (float)sdf.Ny * sdf.H));
			float value = rMax + clear + 6f;
			lo -= new Vector2(value);
			vector += new Vector2(value);
			float num4 = list.Max((Tip t) => t.Top);
			h = Math.Max(sdf.H, 0.3f);
			float num5;
			while (true)
			{
				num5 = 2.001f * h / (0.98f * Math.Max(num, 0.05f));
				nx = (int)((vector.X - lo.X) / h) + 1;
				ny = (int)((vector.Y - lo.Y) / h) + 1;
				nz = (int)MathF.Ceiling(num4 / num5) + 1;
				if ((long)nx * (long)ny * nz <= 60000000)
				{
					break;
				}
				h *= 1.25f;
			}
			int n = nx * ny;
			move = num * num5 * 0.98f;
			float cells = move / h;
			dist = new byte[nz][];
			bool[][] occ = new bool[nz][];
			for (int num6 = 0; num6 < nz; num6++)
			{
				occ[num6] = new bool[n];
			}
			for (int num7 = 0; num7 < sdf.Nz; num7++)
			{
				float num8 = sdf.Z0 + (float)num7 * sdf.H;
				if (num8 > num4 + num5)
				{
					break;
				}
				if ((num7 & 0xF) == 0)
				{
					EvalCancel.Check();
				}
				float[] array = sdf.Slice(num7);
				int num9 = Math.Max(0, (int)MathF.Floor((num8 - sdf.H / 2f) / num5));
				int num10 = Math.Min(nz - 1, (int)MathF.Floor((num8 + sdf.H / 2f) / num5));
				for (int num11 = 0; num11 < sdf.Ny; num11++)
				{
					for (int num12 = 0; num12 < sdf.Nx; num12++)
					{
						if (array[num11 * sdf.Nx + num12] < 0f)
						{
							int num13 = (int)((sdf.Y0 + (float)num11 * sdf.H - lo.Y) / h) * nx + (int)((sdf.X0 + (float)num12 * sdf.H - lo.X) / h);
							for (int num14 = num9; num14 <= num10; num14++)
							{
								occ[num14][num13] = true;
							}
						}
					}
				}
			}
			ParallelOptions parallelOptions = new ParallelOptions
			{
				CancellationToken = EvalCancel.Current
			};
			Parallel.For(0, nz, parallelOptions, (int k) =>
			{
				float[] array4 = Edt(occ[k], nx, ny);
				byte[] array5 = new byte[n];
				for (int i = 0; i < n; i++)
				{
					array5[i] = (byte)Math.Min(255f, array4[i] * 8f);
				}
				dist[k] = array5;
			});
			float num15 = rBr + clear;
			free = new byte[nz][];
			for (int num16 = 0; num16 < nz; num16++)
			{
				free[num16] = new byte[n];
			}
			Parallel.For(0, 6, parallelOptions, (int l) =>
			{
				float num30 = RadiusOf(l) + clear + 0.7f * h;
				bool[] array4 = new bool[n];
				for (int i = 0; i < nz; i++)
				{
					float[] array5 = ((i == 0) ? null : Edt(array4, nx, ny));
					for (int j = 0; j < n; j++)
					{
						array4[j] = (array5 == null || array5[j] <= cells) && (float)(int)dist[i][j] * h / 8f >= num30;
					}
					byte[] array6 = free[i];
					lock (array6)
					{
						for (int k = 0; k < n; k++)
						{
							if (array4[k])
							{
								array6[k] |= (byte)(1 << l);
							}
						}
					}
				}
			});
			List<Node>[] array2 = new List<Node>[nz];
			int num17 = 0;
			foreach (Tip item in list)
			{
				bool flag = false;
				float num18 = Math.Min(item.Top, 12f + 4f * num15 / Math.Max(num, 0.1f));
				int num19 = (int)((item.Top - 0.5f * num5) / num5);
				while (num19 >= 0 && item.Top - (float)num19 * num5 <= num18)
				{
					float num20 = (float)num19 * num5;
					float num21 = item.Top - num20;
					if (!(num21 < 0.8f * num5) && Nearest(num19, item.P, item.P, num21 * num * 0.98f, 0, out var best))
					{
						float num22 = Math.Min(rBr, num2 + (rBr - num2) * num21 / 1.5f);
						bool flag2 = true;
						float num23 = item.Top - 0.6f * num5;
						while ((num23 > num20) & flag2)
						{
							float amount = (item.Top - num23) / num21;
							int num24 = (int)(num23 / num5);
							if (!((float)(num24 + 1) * num5 > item.Top - 0.2f - 1.5f * sdf.H))
							{
								flag2 = DistMm(num24, Vector2.Lerp(item.P, best, amount)) >= ((item.Top - num23 < 1.5f) ? (0.5f * h) : (0.5f * h + num2));
							}
							num23 -= 0.5f * num5;
						}
						if (flag2)
						{
							branches.Add(new SupportBranch(item.Region, new Vector3(best, num20), new Vector3(item.P, item.Top + num3), num22, num2));
							List<Node>[] array3 = array2;
							int num25 = num19;
							(array3[num25] ?? (array3[num25] = new List<Node>())).Add(new Node
							{
								Id = num17++,
								Region = item.Region,
								P = best,
								R = num22,
								Tips = 1
							});
							flag = true;
							break;
						}
					}
					num19--;
				}
				if (!flag)
				{
					bool flag3 = cols.OnPart[item.Col];
					if (flag3 && p.OnlyPlate)
					{
						unreached++;
					}
					else
					{
						cones.Add(new SupportCone(item.Region, item.P, cols.Bottom[item.Col] - (flag3 ? num3 : 0f), item.Top + num3, flag3 ? num2 : rBr, num2, flag3 ? rBr : 0f));
					}
				}
			}
			List<Node> list2 = new List<Node>();
			open = new Dictionary<int, (Vector3, float, Vector2, float)>();
			for (int num26 = nz - 1; num26 >= 0; num26--)
			{
				List<Node> list3 = array2[num26];
				if (list3 != null)
				{
					list2.AddRange(list3);
				}
				if (num26 != 0 && list2.Count != 0)
				{
					EvalCancel.Check();
					if (num26 % 3 == 0 || array2[num26] != null)
					{
						Partners(list2, (float)num26 * num5 * num, rMax);
					}
					Dictionary<int, Node> dictionary2 = list2.ToDictionary((Node a) => a.Id);
					float z = (float)num26 * num5;
					float z2 = (float)(num26 - 1) * num5;
					Dictionary<int, Vector2> dictionary3 = new Dictionary<int, Vector2>();
					List<Node> list4 = (from a in list2
						orderby a.Tips descending, a.Id
						select a).ToList();
					foreach (Node item2 in list4)
					{
						Vector2 q = item2.P;
						if (item2.Partner >= 0 && dictionary2.TryGetValue(item2.Partner, out var value2))
						{
							Vector2 vector2 = (dictionary3.TryGetValue(value2.Id, out var value3) ? value3 : ((item2.P * item2.Tips + value2.P * value2.Tips) / (item2.Tips + value2.Tips)));
							Vector2 vector3 = vector2 - item2.P;
							float num27 = vector3.Length();
							q = ((num27 <= move) ? vector2 : (item2.P + vector3 * (move / num27)));
						}
						if (!Nearest(num26 - 1, q, item2.P, move, LevelOf(item2.R), out var best2))
						{
							best2 = item2.P;
						}
						dictionary3[item2.Id] = best2;
					}
					HashSet<int> hashSet = new HashSet<int>();
					List<Node> list5 = new List<Node>();
					foreach (Node item3 in list4)
					{
						if (hashSet.Contains(item3.Id))
						{
							continue;
						}
						Vector2 vector4 = dictionary3[item3.Id];
						float num28 = Math.Min(item3.R + 0.012f * num5, rMax);
						foreach (Node item4 in list4)
						{
							if (item4.Id != item3.Id && !hashSet.Contains(item4.Id) && item4.Tips <= item3.Tips && (item4.Tips != item3.Tips || item4.Id >= item3.Id) && !(Vector2.Distance(item4.P, vector4) > move) && !(Vector2.Distance(dictionary3[item4.Id], vector4) > Math.Max(item3.R, h)))
							{
								float num29 = MathF.Cbrt(num28 * num28 * num28 + item4.R * item4.R * item4.R);
								if (!(num29 > rMax) && Fits(num26 - 1, vector4, LevelOf(num29 + 0.012f * num5)))
								{
									hashSet.Add(item4.Id);
									Close(item4, z);
									branches.Add(new SupportBranch(item4.Region, new Vector3(vector4, z2), new Vector3(item4.P, z), Math.Min(item4.R + 0.012f * num5, item3.R), item4.R));
									item3.Tips += item4.Tips;
									num28 = Math.Min(num29 + 0.012f * num5, rMax);
								}
							}
						}
						num28 = Math.Min(num28, rMax);
						if (LevelOf(num28) > LevelOf(item3.R) && !Fits(num26 - 1, vector4, LevelOf(num28)))
						{
							num28 = Math.Max(item3.R, RadiusOf(LevelOf(item3.R)));
						}
						Vector2 vector5 = vector4 - item3.P;
						if (num26 == 1)
						{
							Close(item3, z);
							float rA = Math.Max(num28, Math.Min(num28 * 1.6f + 0.4f, DistMm(0, vector4) - 0.5f * clear));
							branches.Add(new SupportBranch(item3.Region, new Vector3(vector4, 0f), new Vector3(item3.P, z), rA, item3.R));
							continue;
						}
						if (!open.TryGetValue(item3.Id, out (Vector3, float, Vector2, float) value4))
						{
							open[item3.Id] = (new Vector3(item3.P, z), item3.R, vector5, num28 - item3.R);
						}
						else if (Vector2.Distance(value4.Item3, vector5) > 0.001f || MathF.Abs(num28 - item3.R - value4.Item4) > 0.0001f)
						{
							Close(item3, z);
							open[item3.Id] = (new Vector3(item3.P, z), item3.R, vector5, num28 - item3.R);
						}
						item3.P = vector4;
						item3.R = num28;
						list5.Add(item3);
					}
					list2 = list5;
				}
			}
		}
		Vector2 Centre(int i, int j)
		{
			return new Vector2(lo.X + ((float)i + 0.5f) * h, lo.Y + ((float)j + 0.5f) * h);
		}
		void Close(Node a, float num30)
		{
			if (open.Remove(a.Id, out (Vector3, float, Vector2, float) value5) && value5.Item1.Z - num30 > 0.0001f)
			{
				branches.Add(new SupportBranch(a.Region, new Vector3(a.P, num30), value5.Item1, a.R, value5.Item2));
			}
		}
		float DistMm(int k, Vector2 vector6)
		{
			int num30 = (int)((vector6.X - lo.X) / h);
			int num31 = (int)((vector6.Y - lo.Y) / h);
			if ((uint)k < (uint)nz && (uint)num30 < (uint)nx && (uint)num31 < (uint)ny)
			{
				return (float)(int)dist[k][num31 * nx + num30] * h / 8f;
			}
			return 1000f;
		}
		bool Fits(int k, Vector2 q2, int l)
		{
			if (Free(k, q2, l))
			{
				return GoesOn(k - 1, q2, l);
			}
			return false;
		}
		bool Free(int k, Vector2 vector6, int l)
		{
			int num30 = (int)((vector6.X - lo.X) / h);
			int num31 = (int)((vector6.Y - lo.Y) / h);
			if ((uint)num30 < (uint)nx && (uint)num31 < (uint)ny)
			{
				return ((free[k][num31 * nx + num30] >> l) & 1) != 0;
			}
			return false;
		}
		bool GoesOn(int k, Vector2 value5, int l)
		{
			if (k < 0)
			{
				return true;
			}
			int num30 = (int)MathF.Ceiling(move / h) + 1;
			int num31 = (int)((value5.X - lo.X) / h);
			int num32 = (int)((value5.Y - lo.Y) / h);
			for (int i = Math.Max(0, num32 - num30); i <= Math.Min(ny - 1, num32 + num30); i++)
			{
				for (int j = Math.Max(0, num31 - num30); j <= Math.Min(nx - 1, num31 + num30); j++)
				{
					if (((free[k][i * nx + j] >> l) & 1) != 0 && Vector2.Distance(Centre(j, i), value5) <= move)
					{
						return true;
					}
				}
			}
			return false;
		}
		int LevelOf(float radius)
		{
			for (int i = 0; i < 6; i++)
			{
				if (radius <= RadiusOf(i) + 0.001f)
				{
					return i;
				}
			}
			return 5;
		}
		bool Nearest(int k, Vector2 vector6, Vector2 from, float reach, int l, out Vector2 reference)
		{
			reference = vector6;
			float num30 = float.MaxValue;
			if (Vector2.Distance(vector6, from) <= reach && Fits(k, vector6, l))
			{
				return true;
			}
			int num31 = (int)MathF.Ceiling(reach / h) + 1;
			int num32 = (int)((from.X - lo.X) / h);
			int num33 = (int)((from.Y - lo.Y) / h);
			for (int i = Math.Max(0, num33 - num31); i <= Math.Min(ny - 1, num33 + num31); i++)
			{
				for (int j = Math.Max(0, num32 - num31); j <= Math.Min(nx - 1, num32 + num31); j++)
				{
					if (((free[k][i * nx + j] >> l) & 1) != 0)
					{
						Vector2 vector7 = Centre(j, i);
						float num34 = Vector2.DistanceSquared(vector7, vector6);
						if (num34 < num30 && Vector2.Distance(vector7, from) <= reach)
						{
							num30 = num34;
							reference = vector7;
						}
					}
				}
			}
			return num30 < float.MaxValue;
		}
		float RadiusOf(int l)
		{
			return rBr + (float)l * (rMax - rBr) / 5f;
		}
	}

	private static void Partners(List<Node> act, float reach, float rMax)
	{
		float cell = 6f;
		Dictionary<(int, int), List<Node>> grid = new Dictionary<(int, int), List<Node>>();
		foreach (Node item in act)
		{
			(int, int) key = ((int)MathF.Floor(item.P.X / cell), (int)MathF.Floor(item.P.Y / cell));
			if (!grid.TryGetValue(key, out List<Node> value))
			{
				value = (grid[key] = new List<Node>());
			}
			value.Add(item);
		}
		int far = 5;
		Parallel.ForEach(act, (Node a) =>
		{
			int num = (int)MathF.Floor(a.P.X / cell);
			int num2 = (int)MathF.Floor(a.P.Y / cell);
			float num3 = Math.Min(2f * reach * 0.8f, (float)far * cell);
			int num4 = -1;
			for (int i = 0; i <= far && !((float)(i - 1) * cell > num3); i++)
			{
				for (int j = num2 - i; j <= num2 + i; j++)
				{
					for (int k = num - i; k <= num + i; k++)
					{
						if (Math.Max(Math.Abs(k - num), Math.Abs(j - num2)) == i && grid.TryGetValue((k, j), out List<Node> value2))
						{
							foreach (Node item2 in value2)
							{
								if (item2 != a && !(a.R * a.R * a.R + item2.R * item2.R * item2.R > rMax * rMax * rMax))
								{
									float num5 = Vector2.Distance(a.P, item2.P);
									if (num5 < num3 || (num5 == num3 && item2.Id < num4))
									{
										num3 = num5;
										num4 = item2.Id;
									}
								}
							}
						}
					}
				}
			}
			a.Partner = num4;
		});
	}

	private static List<Tip> Tips(SupportColumns cols, Dictionary<int, SupportRegion> mine, float spacing)
	{
		List<Tip> list = new List<Tip>();
		List<(float, int, int)> list2 = new List<(float, int, int)>();
		for (int i = 0; i < cols.Nx * cols.Ny; i++)
		{
			for (int j = cols.Start[i]; j < cols.Start[i + 1]; j++)
			{
				if (mine.ContainsKey(cols.Region[j]))
				{
					list2.Add((cols.Top[j], i, j));
				}
			}
		}
		list2.Sort(((float top, int cell, int k) a, (float top, int cell, int k) b) =>
		{
			int num6 = MathF.Round(a.top, 2).CompareTo(MathF.Round(b.top, 2));
			return (num6 == 0) ? a.cell.CompareTo(b.cell) : num6;
		});
		Dictionary<(int, int, int), List<Vector2>> dictionary = new Dictionary<(int, int, int), List<Vector2>>();
		foreach (var item4 in list2)
		{
			float item = item4.Item1;
			int item2 = item4.Item2;
			int item3 = item4.Item3;
			int num = cols.Region[item3];
			Vector2 q = new Vector2(cols.X0 + ((float)(item2 % cols.Nx) + 0.5f) * cols.H, cols.Y0 + ((float)(item2 / cols.Nx) + 0.5f) * cols.H);
			int num2 = (int)MathF.Floor(q.X / spacing);
			int num3 = (int)MathF.Floor(q.Y / spacing);
			bool flag = false;
			for (int num4 = num3 - 1; num4 <= num3 + 1; num4++)
			{
				if (flag)
				{
					break;
				}
				for (int num5 = num2 - 1; num5 <= num2 + 1; num5++)
				{
					if (flag)
					{
						break;
					}
					if (dictionary.TryGetValue((num, num5, num4), out var value))
					{
						flag = value.Any((Vector2 o) => Vector2.DistanceSquared(o, q) < spacing * spacing);
					}
				}
			}
			if (!flag)
			{
				if (!dictionary.TryGetValue((num, num2, num3), out var value2))
				{
					value2 = (dictionary[(num, num2, num3)] = new List<Vector2>());
				}
				value2.Add(q);
				list.Add(new Tip
				{
					Region = num,
					P = q,
					Top = item,
					Col = item3
				});
			}
		}
		return list;
	}

	private static float[] Edt(bool[] on, int nx, int ny)
	{
		float[] f = new float[nx * ny];
		for (int i = 0; i < f.Length; i++)
		{
			f[i] = (on[i] ? 0f : 1E+10f);
		}
		int num = Math.Max(nx, ny);
		int[] v = new int[num];
		float[] z = new float[num + 1];
		float[] g = new float[num];
		for (int j = 0; j < nx; j++)
		{
			Pass(j, nx, ny);
		}
		for (int k = 0; k < ny; k++)
		{
			Pass(k * nx, 1, nx);
		}
		for (int l = 0; l < f.Length; l++)
		{
			f[l] = ((f[l] >= 1E+10f) ? 10000f : MathF.Sqrt(f[l]));
		}
		return f;
		void Pass(int start, int stride, int n)
		{
			int num2 = -1;
			for (int m = 0; m < n; m++)
			{
				float num3 = f[start + m * stride];
				if (!(num3 >= 1E+10f))
				{
					float num4 = float.NegativeInfinity;
					while (num2 >= 0)
					{
						int num5 = v[num2];
						num4 = (num3 + (float)(m * m) - (f[start + num5 * stride] + (float)(num5 * num5))) / (2f * (float)(m - num5));
						if (num4 > z[num2])
						{
							break;
						}
						num2--;
					}
					if (num2 < 0)
					{
						num4 = float.NegativeInfinity;
					}
					num2++;
					v[num2] = m;
					z[num2] = num4;
					z[num2 + 1] = float.PositiveInfinity;
				}
			}
			if (num2 >= 0)
			{
				int num6 = 0;
				for (int num7 = 0; num7 < n; num7++)
				{
					for (; num6 < num2 && z[num6 + 1] < (float)num7; num6++)
					{
					}
					float num8 = num7 - v[num6];
					g[num7] = num8 * num8 + f[start + v[num6] * stride];
				}
				for (int num9 = 0; num9 < n; num9++)
				{
					f[start + num9 * stride] = g[num9];
				}
			}
		}
	}
}
