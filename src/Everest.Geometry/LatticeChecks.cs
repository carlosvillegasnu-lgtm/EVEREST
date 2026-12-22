using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Everest.Core;
using PicoGK;

namespace Everest.Geometry;

public static class LatticeChecks
{
	public sealed record Result(Dictionary<string, double> Metrics, Voxels Marks, Voxels? Loose);

	public static Result Run(Voxels lattice, Solid part, float minWall, bool collectLoose = false)
	{
		SdfStack st;
		int gx;
		int gy;
		float h;
		using (Trace.Lib("EVEREST", "lattice: comprobaciones LPBF (piezas sueltas, paredes, polvo atrapado)"))
		{
			Dictionary<string, double> dictionary = new Dictionary<string, double>();
			Library lib = lattice.lib;
			st = new SdfStack(lattice);
			int nx = st.Nx;
			int ny = st.Ny;
			int nz = st.Nz;
			int i;
			for (i = 1; (long)(nx / i + 1) * (long)(ny / i + 1) * (nz / i + 1) > 60000000; i++)
			{
			}
			gx = nx / i + 1;
			gy = ny / i + 1;
			int num = nz / i + 1;
			bool[] array = new bool[(long)gx * (long)gy * num];
			for (int j = 0; j < num; j++)
			{
				EvalCancel.Check();
				float[] array2 = st.Slice(j * i);
				for (int k = 0; k < gy; k++)
				{
					for (int l = 0; l < gx; l++)
					{
						int num2 = Math.Min(l * i, nx - 1);
						int num3 = Math.Min(k * i, ny - 1);
						array[((long)j * (long)gy + k) * gx + l] = array2[num3 * nx + num2] <= 0f;
					}
				}
			}
			h = st.H * (float)i;
			int[] array3 = Label(array, gx, gy, num, six: true, out List<long> sizes);
			int main = ((sizes.Count == 0) ? (-1) : sizes.IndexOf(sizes.Max()));
			long num4 = sizes.Where((long s, int num16) => num16 != main).Sum();
			dictionary["loose_pieces"] = Math.Max(0, sizes.Count - 1);
			dictionary["loose_volume_mm3"] = Math.Round((float)num4 * h * h * h, 2);
			bool[] array4 = new bool[array.Length];
			for (long num5 = 0L; num5 < array.Length; num5++)
			{
				array4[num5] = !array[num5];
			}
			int[] array5 = Label(array4, gx, gy, num, six: true, out List<long> sizes2, borderTouches: true, out List<bool> touches);
			long num6 = 0L;
			for (int num7 = 0; num7 < sizes2.Count; num7++)
			{
				if (!touches[num7])
				{
					num6 += sizes2[num7];
				}
			}
			dictionary["trapped_powder_mm3"] = Math.Round((float)num6 * h * h * h, 1);
			dictionary["trapped_powder_pct"] = ((part.VolumeMm3 > 0.0) ? Math.Round((double)((float)(100 * num6) * h * h * h) / part.VolumeMm3, 2) : 0.0);
			double num8 = 0.0;
			Voxels voxels2;
			using (Voxels v = lattice.PkOffset((0f - minWall) / 2f * 0.98f))
			{
				using Voxels o = v.PkOffset(minWall / 2f * 0.98f);
				using Voxels voxels = lattice.PkSubtract(o);
				float num9 = MathF.Max(lib.fVoxelSize, 0.05f);
				using Voxels v2 = voxels.PkOffset(-0.75f * num9);
				using Voxels v3 = v2.PkOffset(0.75f * num9);
				voxels2 = v3.PkIntersect(voxels);
				num8 = Solid.MeasureVolume(voxels2);
			}
			dictionary["thin_wall_mm3"] = Math.Round(num8, 2);
			dictionary["thin_wall_pct"] = Math.Round(100.0 * num8 / Math.Max(Solid.MeasureVolume(lattice), 1E-09), 2);
			double num10;
			double num11;
			using (Mesh m = lattice.PkMesh())
			{
				(num10, num11) = OverhangNode.Measure(m, 45.0, lattice.PkBounds().vecMin.Z, Math.Max(lib.fVoxelSize, 0.05));
			}
			dictionary["overhang_pct"] = ((num11 > 0.0) ? Math.Round(100.0 * num10 / num11, 2) : 0.0);
			Voxels voxels3 = null;
			if (collectLoose && num4 > 0)
			{
				using Mesh mesh = new Mesh(lib);
				for (long num12 = 0L; num12 < array3.Length; num12++)
				{
					if (array3[num12] >= 0 && array3[num12] != main)
					{
						AddCube(mesh, P(num12), h * 1.5f);
					}
				}
				voxels3 = new Voxels(lib);
				voxels3.PkRenderMesh(mesh);
			}
			Voxels voxels4 = voxels2;
			List<Vector3> list = new List<Vector3>();
			for (long num13 = 0L; num13 < array3.Length; num13++)
			{
				if ((array3[num13] >= 0 && array3[num13] != main) || (array5[num13] >= 0 && !touches[array5[num13]] && (float)num6 * h * h * h > 1f))
				{
					list.Add(P(num13));
				}
			}
			if (list.Count > 0)
			{
				using Mesh mesh2 = new Mesh(lib);
				int num14 = Math.Max(1, list.Count / 200000);
				for (int num15 = 0; num15 < list.Count; num15 += num14)
				{
					AddCube(mesh2, list[num15], h * (float)num14);
				}
				using Voxels voxels5 = new Voxels(lib);
				voxels5.PkRenderMesh(mesh2);
				voxels4.PkAdd(voxels5);
			}
			return new Result(dictionary, voxels4, voxels3);
		}
		Vector3 P(long num17)
		{
			long num16 = num17 % gx;
			long num18 = num17 / gx % gy;
			long num19 = num17 / ((long)gx * (long)gy);
			return new Vector3(st.X0 + (float)num16 * h, st.Y0 + (float)num18 * h, st.Z0 + (float)num19 * h);
		}
	}

	private static void AddCube(Mesh mesh, Vector3 c, float s)
	{
		float num = s / 2f;
		Vector3[] array = new Vector3[8];
		for (int i = 0; i < 8; i++)
		{
			array[i] = c + new Vector3(((i & 1) == 0) ? (0f - num) : num, ((i & 2) == 0) ? (0f - num) : num, ((i & 4) == 0) ? (0f - num) : num);
		}
		int[][] array2 = new int[6][]
		{
			new int[4] { 0, 2, 3, 1 },
			new int[4] { 4, 5, 7, 6 },
			new int[4] { 0, 1, 5, 4 },
			new int[4] { 2, 6, 7, 3 },
			new int[4] { 0, 4, 6, 2 },
			new int[4] { 1, 3, 7, 5 }
		};
		foreach (int[] array3 in array2)
		{
			mesh.nAddTriangle(in array[array3[0]], in array[array3[1]], in array[array3[2]]);
			mesh.nAddTriangle(in array[array3[0]], in array[array3[2]], in array[array3[3]]);
		}
	}

	private static int[] Label(bool[] on, int gx, int gy, int gz, bool six, out List<long> sizes)
	{
		List<bool> touches;
		return Label(on, gx, gy, gz, six, out sizes, borderTouches: false, out touches);
	}

	private static int[] Label(bool[] on, int gx, int gy, int gz, bool six, out List<long> sizes, bool borderTouches, out List<bool> touches)
	{
		int[] label = new int[on.Length];
		Array.Fill(label, -1);
		sizes = new List<long>();
		touches = new List<bool>();
		Queue<long> queue = new Queue<long>();
		long num = (long)gx * (long)gy;
		for (long num2 = 0L; num2 < on.Length; num2++)
		{
			if (!on[num2] || label[num2] >= 0)
			{
				continue;
			}
			int id = sizes.Count;
			long num3 = 0L;
			bool item = false;
			label[num2] = id;
			queue.Enqueue(num2);
			while (queue.Count > 0)
			{
				long num4 = queue.Dequeue();
				num3++;
				long num5 = num4 % gx;
				long num6 = num4 / gx % gy;
				long num7 = num4 / num;
				if (num5 == 0L || num6 == 0L || num7 == 0L || num5 == gx - 1 || num6 == gy - 1 || num7 == gz - 1)
				{
					item = true;
				}
				if (num5 > 0)
				{
					Try(num4 - 1);
				}
				if (num5 < gx - 1)
				{
					Try(num4 + 1);
				}
				if (num6 > 0)
				{
					Try(num4 - gx);
				}
				if (num6 < gy - 1)
				{
					Try(num4 + gx);
				}
				if (num7 > 0)
				{
					Try(num4 - num);
				}
				if (num7 < gz - 1)
				{
					Try(num4 + num);
				}
			}
			sizes.Add(num3);
			touches.Add(item);
			void Try(long j)
			{
				if (on[j] && label[j] < 0)
				{
					label[j] = id;
					queue.Enqueue(j);
				}
			}
		}
		return label;
	}
}
