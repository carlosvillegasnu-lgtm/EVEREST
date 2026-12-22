using System;
using System.Collections.Generic;
using System.Linq;
using Everest.Core;
using Everest.Geometry;
using ILGPU;
using ILGPU.Runtime;
using PicoGK;

namespace Everest.Gpu;

public sealed class GpuLattice : IGradedEvaluator, IDisposable
{
	public struct KernelArgs
	{
		public int X0;

		public int Y0;

		public int Z0;

		public int Nx;

		public int Ny;

		public int Nz;

		public float H;

		public float Ox;

		public float Oy;

		public float Oz;

		public float G;

		public int Gx;

		public int Gy;

		public int Gz;

		public int TypeA;

		public int TypeB;

		public int Mixed;

		public float MinWall;
	}

	private const string Lib = "ILGPU (GPU)";

	private readonly Context _ctx;

	private readonly Accelerator _acc;

	private readonly Action<Index3D, ArrayView<float>, ArrayView<float>, KernelArgs> _kernel;

	private readonly object _lock = new object();

	public string Device { get; }

	private GpuLattice(Context ctx, Accelerator acc)
	{
		_ctx = ctx;
		_acc = acc;
		Device = $"{acc.AcceleratorType}: {acc.Name}";
		_kernel = acc.LoadAutoGroupedStreamKernel<Index3D, ArrayView<float>, ArrayView<float>, KernelArgs>(Kernel);
	}

	public static GpuLattice? Create(bool cpuForTests = false)
	{
		try
		{
			Context context = Context.Create((Context.Builder b) =>
			{
				b.Default().Math(MathMode.Fast32BitOnly);
			});
			List<Device> source = context.Devices.ToList();
			Device device = (cpuForTests ? source.FirstOrDefault((Device d) => d.AcceleratorType == AcceleratorType.CPU) : (source.FirstOrDefault((Device d) => d.AcceleratorType == AcceleratorType.Cuda) ?? source.FirstOrDefault((Device d) => d.AcceleratorType == AcceleratorType.OpenCL)));
			if (device == null)
			{
				context.Dispose();
				return null;
			}
			return new GpuLattice(context, device.CreateAccelerator(context));
		}
		catch
		{
			return null;
		}
	}

	public static IReadOnlyList<string> Devices()
	{
		try
		{
			using Context context = Context.Create((Context.Builder b) =>
			{
				b.Default();
			});
			return context.Devices.Select((Device d) => $"{d.AcceleratorType}: {d.Name} ({d.MemorySize / 1048576} MB)").ToList();
		}
		catch (Exception ex)
		{
			return Lista.De<string>("ILGPU no disponible: " + ex.Message);
		}
	}

	public bool TryIntersect(Voxels part, GradedField f, out Voxels? lattice, out string device)
	{
		lattice = null;
		device = Device;
		ParallelImplicit.Lattice? lattice2 = ParallelImplicit.LatticeOf(part);
		if (lattice2.HasValue)
		{
			ParallelImplicit.Lattice valueOrDefault = lattice2.GetValueOrDefault();
			if (valueOrDefault.Count <= 400000000)
			{
				try
				{
					float[] asArray1D;
					lock (_lock)
					{
						using (Trace.Lib("ILGPU (GPU)", $"lattice en la GPU ({_acc.Name}, {(double)valueOrDefault.Count / 1000000.0:0.0} M vóxeles)"))
						{
							using MemoryBuffer1D<float, Stride1D.Dense> memoryBuffer1D = _acc.Allocate1D(f.Data);
							using MemoryBuffer1D<float, Stride1D.Dense> memoryBuffer1D2 = _acc.Allocate1D<float>(valueOrDefault.Count);
							KernelArgs arg = new KernelArgs
							{
								X0 = valueOrDefault.X0,
								Y0 = valueOrDefault.Y0,
								Z0 = valueOrDefault.Z0,
								Nx = valueOrDefault.Nx,
								Ny = valueOrDefault.Ny,
								Nz = valueOrDefault.Nz,
								H = valueOrDefault.H,
								Ox = f.Origin.X,
								Oy = f.Origin.Y,
								Oz = f.Origin.Z,
								G = f.H,
								Gx = f.Nx,
								Gy = f.Ny,
								Gz = f.Nz,
								TypeA = f.TypeA,
								TypeB = f.TypeB,
								Mixed = (f.Mixed ? 1 : 0),
								MinWall = f.MinWall
							};
							_kernel(new Index3D(valueOrDefault.Nx, valueOrDefault.Ny, valueOrDefault.Nz), memoryBuffer1D.View, memoryBuffer1D2.View, arg);
							_acc.Synchronize();
							asArray1D = memoryBuffer1D2.GetAsArray1D();
						}
					}
					lattice = ParallelImplicit.IntersectTable(part, valueOrDefault, asArray1D, f.Sheet);
					return true;
				}
				catch
				{
					return false;
				}
			}
		}
		return false;
	}

	private static void Kernel(Index3D i, ArrayView<float> d, ArrayView<float> o, KernelArgs a)
	{
		float num = (float)(i.X + a.X0) * a.H;
		float num2 = (float)(i.Y + a.Y0) * a.H;
		float num3 = (float)(i.Z + a.Z0) * a.H;
		float num4 = (num - a.Ox) / a.G;
		float num5 = (num2 - a.Oy) / a.G;
		float num6 = (num3 - a.Oz) / a.G;
		int num7 = Clamp((int)XMathFloor(num4), 0, a.Gx - 2);
		int num8 = Clamp((int)XMathFloor(num5), 0, a.Gy - 2);
		int num9 = Clamp((int)XMathFloor(num6), 0, a.Gz - 2);
		float num10 = Clamp01(num4 - (float)num7);
		float num11 = Clamp01(num5 - (float)num8);
		float num12 = Clamp01(num6 - (float)num9);
		float num13 = 0f;
		float num14 = 0f;
		float num15 = 0f;
		float num16 = 0f;
		float num17 = 0f;
		float num18 = 0f;
		float num19 = 0f;
		float num20 = 0f;
		float num21 = 0f;
		float num22 = 0f;
		float num23 = 0f;
		float num24 = 0f;
		float num25 = 0f;
		float num26 = 0f;
		for (int j = 0; j < 8; j++)
		{
			int num27 = j & 1;
			int num28 = (j >> 1) & 1;
			int num29 = j >> 2;
			float num30 = ((num27 == 1) ? num10 : (1f - num10)) * ((num28 == 1) ? num11 : (1f - num11)) * ((num29 == 1) ? num12 : (1f - num12));
			long num31 = ((long)((num9 + num29) * a.Gy + (num8 + num28)) * (long)a.Gx + (num7 + num27)) * 15;
			num13 += num30 * d[num31];
			num14 += num30 * d[num31 + 1];
			num15 += num30 * d[num31 + 2];
			num16 += num30 * d[num31 + 3];
			num17 += num30 * d[num31 + 4];
			num18 += num30 * d[num31 + 5];
			num19 += num30 * d[num31 + 6];
			num20 += num30 * d[num31 + 7];
			num21 += num30 * d[num31 + 8];
			num22 += num30 * d[num31 + 9];
			num23 += num30 * d[num31 + 10];
			num24 += num30 * d[num31 + 11];
			num25 += num30 * d[num31 + 12];
			num26 += num30 * d[num31 + 13];
		}
		num25 = MathF.Max(num25, a.MinWall);
		float num32;
		if (a.Mixed == 0 || num26 <= 0.001f)
		{
			num32 = MathF.Abs(Dist(a.TypeA, num13, num14, num15, num16, num17, num18, num19, num20, num21, num22, num23, num24)) - num25 / 2f;
		}
		else if (num26 >= 0.999f)
		{
			num32 = MathF.Abs(Dist(a.TypeB, num13, num14, num15, num16, num17, num18, num19, num20, num21, num22, num23, num24)) - num25 / 2f;
		}
		else
		{
			float num33 = MathF.Max(num25 * (1f - num26), a.MinWall);
			float num34 = MathF.Max(num25 * num26, a.MinWall);
			float x = MathF.Abs(Dist(a.TypeA, num13, num14, num15, num16, num17, num18, num19, num20, num21, num22, num23, num24)) - num33 / 2f;
			float y = MathF.Abs(Dist(a.TypeB, num13, num14, num15, num16, num17, num18, num19, num20, num21, num22, num23, num24)) - num34 / 2f;
			num32 = MathF.Min(x, y);
		}
		o[((long)i.Z * (long)a.Ny + i.Y) * a.Nx + i.X] = num32;
	}

	private static float XMathFloor(float v)
	{
		return MathF.Floor(v);
	}

	private static int Clamp(int v, int lo, int hi)
	{
		if (v >= lo)
		{
			if (v <= hi)
			{
				return v;
			}
			return hi;
		}
		return lo;
	}

	private static float Clamp01(float v)
	{
		if (!(v < 0f))
		{
			if (!(v > 1f))
			{
				return v;
			}
			return 1f;
		}
		return 0f;
	}

	private static float Dist(int type, float q0, float q1, float q2, float j0, float j1, float j2, float j3, float j4, float j5, float j6, float j7, float j8)
	{
		float x = (float)Math.PI * 2f * q0;
		float x2 = (float)Math.PI * 2f * q1;
		float x3 = (float)Math.PI * 2f * q2;
		float num = MathF.Sin(x);
		float num2 = MathF.Cos(x);
		float num3 = MathF.Sin(x2);
		float num4 = MathF.Cos(x2);
		float num5 = MathF.Sin(x3);
		float num6 = MathF.Cos(x3);
		float num7;
		float num8;
		float num9;
		float num10;
		switch (type)
		{
		case 1:
			num7 = num2 + num4 + num6;
			num8 = 0f - num;
			num9 = 0f - num3;
			num10 = 0f - num5;
			break;
		case 2:
			num7 = num * num3 * num5 + num * num4 * num6 + num2 * num3 * num6 + num2 * num4 * num5;
			num8 = num2 * num3 * num5 + num2 * num4 * num6 - num * num3 * num6 - num * num4 * num5;
			num9 = num * num4 * num5 - num * num3 * num6 + num2 * num4 * num6 - num2 * num3 * num5;
			num10 = num * num3 * num6 - num * num4 * num5 - num2 * num3 * num5 + num2 * num4 * num6;
			break;
		case 3:
			num7 = 3f * (num2 + num4 + num6) + 4f * num2 * num4 * num6;
			num8 = -3f * num - 4f * num * num4 * num6;
			num9 = -3f * num3 - 4f * num2 * num3 * num6;
			num10 = -3f * num5 - 4f * num2 * num4 * num5;
			break;
		default:
			num7 = num * num4 + num3 * num6 + num5 * num2;
			num8 = num2 * num4 - num5 * num;
			num9 = (0f - num) * num3 + num4 * num6;
			num10 = (0f - num3) * num5 + num6 * num2;
			break;
		}
		num8 *= (float)Math.PI * 2f;
		num9 *= (float)Math.PI * 2f;
		num10 *= (float)Math.PI * 2f;
		float num11 = j0 * num8 + j3 * num9 + j6 * num10;
		float num12 = j1 * num8 + j4 * num9 + j7 * num10;
		float num13 = j2 * num8 + j5 * num9 + j8 * num10;
		float x4 = MathF.Sqrt(num11 * num11 + num12 * num12 + num13 * num13);
		float y = (float)Math.PI / 10f * MathF.Sqrt(j0 * j0 + j4 * j4 + j8 * j8) / MathF.Sqrt(3f);
		return num7 / MathF.Max(x4, y);
	}

	public void Dispose()
	{
		_acc.Dispose();
		_ctx.Dispose();
	}
}
