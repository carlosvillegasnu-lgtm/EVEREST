using Everest.Core;
using PicoGK;
using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Everest.Geometry;

/// <summary>
/// PicoGK asks an implicit for its value point by point on a single thread, and always exactly on the voxel lattice
/// (multiples of the voxel size). For expensive fields (distance to a surface, channel sweeps…) we evaluate the whole
/// lattice inside the box first, in parallel on every core, and PicoGK then just reads the table.
/// </summary>
public static class ParallelImplicit
{


    sealed class Table(float h, int x0, int y0, int z0, int nx, int ny, int nz, float[] v, Func<Vector3, float> f) : IImplicit
    {
        public float fSignedDistance(in Vector3 p)
        {
            int x = (int)MathF.Round(p.X / h) - x0, y = (int)MathF.Round(p.Y / h) - y0, z = (int)MathF.Round(p.Z / h) - z0;
            if ((uint)x < (uint)nx && (uint)y < (uint)ny && (uint)z < (uint)nz) return v[((long)z * ny + y) * nx + x];
            return f(p); // outside the table (PicoGK's margin): evaluate directly
        }
    }

	public readonly record struct Lattice(int X0, int Y0, int Z0, int Nx, int Ny, int Nz, float H)
	{
		public long Count => (long)Nx * (long)Ny * Nz;
	}

	private const long MaxPoints = 120000000L;

	private static IImplicit Tabulate(Func<Vector3, float> f, Vector3 lo, Vector3 hi, float h, int margin = 4)
	{
		using (Trace.Lib("EVEREST", $"evaluar el campo implícito en paralelo ({Environment.ProcessorCount} hilos)"))
		{
			int x0 = (int)MathF.Floor(lo.X / h) - margin;
			int y0 = (int)MathF.Floor(lo.Y / h) - margin;
			int z0 = (int)MathF.Floor(lo.Z / h) - margin;
			int nx = (int)MathF.Ceiling(hi.X / h) + margin - x0 + 1;
			int ny = (int)MathF.Ceiling(hi.Y / h) + margin - y0 + 1;
			int num = (int)MathF.Ceiling(hi.Z / h) + margin - z0 + 1;
			if ((long)nx * (long)ny * num > 120000000)
			{
				return new FuncImplicit(f);
			}
			float[] v = new float[(long)nx * (long)ny * num];
			CancellationToken token = EvalCancel.Current;
			Parallel.For(0, num, new ParallelOptions
			{
				CancellationToken = token
			}, (int num3) =>
			{
				token.ThrowIfCancellationRequested();
				for (int i = 0; i < ny; i++)
				{
					long num2 = ((long)num3 * (long)ny + i) * nx;
					for (int j = 0; j < nx; j++)
					{
						v[num2 + j] = f(new Vector3((float)(j + x0) * h, (float)(i + y0) * h, (float)(num3 + z0) * h));
					}
				}
			});
			return new Table(h, x0, y0, z0, nx, ny, num, v, f);
		}
	}

	public static Voxels Render(Library lib, Func<Vector3, float> f, Vector3 lo, Vector3 hi)
	{
		float fVoxelSize = lib.fVoxelSize;
		long num = (long)Math.Ceiling((hi.X - lo.X) / fVoxelSize + 9f) * (long)Math.Ceiling((hi.Y - lo.Y) / fVoxelSize + 9f) * (long)Math.Ceiling((hi.Z - lo.Z) / fVoxelSize + 9f);
		int num2 = (int)Math.Max(1.0, Math.Ceiling((double)num / 60000000.0));
		Voxels voxels = new Voxels(lib);
		for (int i = 0; i < num2; i++)
		{
			float z = lo.Z + (hi.Z - lo.Z) * (float)i / (float)num2;
			float z2 = lo.Z + (hi.Z - lo.Z) * (float)(i + 1) / (float)num2;
			Vector3 vecSetMin = new Vector3(lo.X, lo.Y, z);
			Vector3 vecSetMax = new Vector3(hi.X, hi.Y, z2);
			if (num2 == 1)
			{
				voxels.PkRenderImplicit(Tabulate(f, vecSetMin, vecSetMax, fVoxelSize), new BBox3(in vecSetMin, in vecSetMax));
				continue;
			}
			using Voxels voxels2 = new Voxels(lib);
			Vector3 vecSetMin2 = vecSetMin - new Vector3(0f, 0f, fVoxelSize);
			Vector3 vecSetMax2 = vecSetMax + new Vector3(0f, 0f, fVoxelSize);
			voxels2.PkRenderImplicit(Tabulate(f, vecSetMin2, vecSetMax2, fVoxelSize), new BBox3(in vecSetMin2, in vecSetMax2));
			voxels.PkAdd(voxels2);
		}
		return voxels;
	}

	public static Lattice? LatticeOf(Voxels v, int margin = 4)
	{
		BBox3 bBox = v.PkBounds();
		if (bBox.bIsEmpty())
		{
			return null;
		}
		float fVoxelSize = v.lib.fVoxelSize;
		Vector3 vecMin = bBox.vecMin;
		Vector3 vecMax = bBox.vecMax;
		int num = (int)MathF.Floor(vecMin.X / fVoxelSize) - margin;
		int num2 = (int)MathF.Floor(vecMin.Y / fVoxelSize) - margin;
		int num3 = (int)MathF.Floor(vecMin.Z / fVoxelSize) - margin;
		int nx = (int)MathF.Ceiling(vecMax.X / fVoxelSize) + margin - num + 1;
		int ny = (int)MathF.Ceiling(vecMax.Y / fVoxelSize) + margin - num2 + 1;
		int nz = (int)MathF.Ceiling(vecMax.Z / fVoxelSize) + margin - num3 + 1;
		return new Lattice(num, num2, num3, nx, ny, nz, fVoxelSize);
	}

	public static Voxels IntersectTable(Voxels v, Lattice l, float[] values, Func<Vector3, float> fallback)
	{
		return v.PkIntersectImplicit(new Table(l.H, l.X0, l.Y0, l.Z0, l.Nx, l.Ny, l.Nz, values, fallback));
	}

	public static Voxels Intersect(Voxels v, Func<Vector3, float> f)
	{
		BBox3 bBox = v.PkBounds();
		if (bBox.bIsEmpty())
		{
			return v.PkDuplicate();
		}
		return v.PkIntersectImplicit(Tabulate(f, bBox.vecMin, bBox.vecMax, v.lib.fVoxelSize));
	}
}

