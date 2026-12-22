using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Everest.Core;

namespace Everest.Geometry;

public sealed class GradedField
{
	public readonly Vector3 Origin;

	public readonly float H;

	public readonly int Nx;

	public readonly int Ny;

	public readonly int Nz;

	public readonly float[] Data;

	public const int Stride = 15;

	public readonly int TypeA;

	public readonly int TypeB;

	public readonly float MinWall;

	public readonly bool Mixed;

	public static readonly string[] TypeNames = new string[4] { "gyroid", "schwarz_p", "diamond", "neovius" };

	public static int TypeIndex(string t)
	{
		return Math.Max(0, Array.IndexOf(TypeNames, t));
	}

	public GradedField(Vector3 lo, Vector3 hi, Func<Vector3, float> cell, Func<Vector3, float> thick, Func<Vector3, float> blend, string typeA, string typeB, float minWall, bool cellVaries)
	{
		GradedField gradedField = this;
		using (Trace.Lib("EVEREST", "lattice: mapa de fase, espesor y transición en la rejilla gruesa"))
		{
			float num = float.MaxValue;
			float num2 = 0f;
			Vector3 vector = hi - lo;
			float num3 = MathF.Max(vector.X, MathF.Max(vector.Y, vector.Z));
			H = MathF.Max(num3 / 90f, 0.25f);
			Origin = lo - new Vector3(2f * H);
			Nx = (int)MathF.Ceiling(vector.X / H) + 5;
			Ny = (int)MathF.Ceiling(vector.Y / H) + 5;
			Nz = (int)MathF.Ceiling(vector.Z / H) + 5;
			TypeA = TypeIndex(typeA);
			TypeB = TypeIndex(typeB);
			MinWall = minWall;
			Mixed = typeA != typeB;
			int num4 = Nx * Ny * Nz;
			Data = new float[num4 * 15];
			float[] cs = new float[num4];
			Parallel.For(0, Nz, (int z) =>
			{
				for (int i = 0; i < gradedField.Ny; i++)
				{
					for (int j = 0; j < gradedField.Nx; j++)
					{
						int num8 = (z * gradedField.Ny + i) * gradedField.Nx + j;
						Vector3 arg = gradedField.Origin + new Vector3(j, i, z) * gradedField.H;
						float num9 = MathF.Max(cell(arg), 0.2f);
						cs[num8] = num9;
						gradedField.Data[num8 * 15 + 12] = thick(arg);
						gradedField.Data[num8 * 15 + 13] = (gradedField.Mixed ? blend(arg) : 0f);
						gradedField.Data[num8 * 15 + 14] = num9;
					}
				}
			});
			float[] array = cs;
			foreach (float y in array)
			{
				num = MathF.Min(num, y);
				num2 = MathF.Max(num2, y);
			}
			if (!cellVaries || num2 - num < 0.0001f * num2)
			{
				float c = cs[0];
				Parallel.For(0, num4, (int i) =>
				{
					int num8 = i % gradedField.Nx;
					int num9 = i / gradedField.Nx % gradedField.Ny;
					int num10 = i / (gradedField.Nx * gradedField.Ny);
					Vector3 vector2 = gradedField.Origin + new Vector3(num8, num9, num10) * gradedField.H;
					gradedField.Data[i * 15] = vector2.X / c;
					gradedField.Data[i * 15 + 1] = vector2.Y / c;
					gradedField.Data[i * 15 + 2] = vector2.Z / c;
					for (int j = 0; j < 9; j++)
					{
						gradedField.Data[i * 15 + 3 + j] = ((j % 4 == 0) ? (1f / c) : 0f);
					}
				});
				return;
			}
			for (int num6 = 0; num6 < 3; num6++)
			{
				float[] array2 = SolvePhase(cs, num6);
				for (int num7 = 0; num7 < num4; num7++)
				{
					Data[num7 * 15 + num6] = array2[num7];
				}
			}
			Parallel.For(0, Nz, (int z) =>
			{
				int i;
				for (i = 0; i < gradedField.Ny; i++)
				{
					int x;
					for (x = 0; x < gradedField.Nx; x++)
					{
						int i2 = (z * gradedField.Ny + i) * gradedField.Nx + x;
						int k;
						for (k = 0; k < 3; k++)
						{
							gradedField.Data[i2 * 15 + 3 + 3 * k] = D(0);
							gradedField.Data[i2 * 15 + 4 + 3 * k] = D(1);
							gradedField.Data[i2 * 15 + 5 + 3 * k] = D(2);
							float D(int ax)
							{
								int num8 = i2;
								int num9 = i2;
								float num10 = 0f;
								int num11 = ax switch
								{
									1 => gradedField.Nx, 
									0 => 1, 
									_ => gradedField.Nx * gradedField.Ny, 
								};
								int num12 = ax switch
								{
									1 => i, 
									0 => x, 
									_ => z, 
								};
								int num13 = ax switch
								{
									1 => gradedField.Ny, 
									0 => gradedField.Nx, 
									_ => gradedField.Nz, 
								};
								if (num12 > 0)
								{
									num8 = i2 - num11;
									num10 += gradedField.H;
								}
								if (num12 < num13 - 1)
								{
									num9 = i2 + num11;
									num10 += gradedField.H;
								}
								if (!(num10 > 0f))
								{
									return 0f;
								}
								return (gradedField.Data[num9 * 15 + k] - gradedField.Data[num8 * 15 + k]) / num10;
							}
						}
					}
				}
			});
		}
	}

	private float[] SolvePhase(float[] c, int axis)
	{
		int sx;
		int sy;
		int sz;
		double[] diag;
		using (Trace.Lib("EVEREST", $"lattice: fase de la celda variable (Poisson, eje {"XYZ"[axis]})"))
		{
			int num = c.Length;
			sx = 1;
			sy = Nx;
			sz = Nx * Ny;
			double[] array = new double[num];
			diag = new double[num];
			for (int i = 0; i < Nz; i++)
			{
				for (int j = 0; j < Ny; j++)
				{
					for (int k = 0; k < Nx; k++)
					{
						int num2 = (i * Ny + j) * Nx + k;
						for (int l = 0; l < 3; l++)
						{
							if (l switch
							{
								1 => j, 
								0 => k, 
								_ => i, 
							} < l switch
							{
								1 => Ny, 
								0 => Nx, 
								_ => Nz, 
							} - 1)
							{
								int num3 = num2 + S(l);
								diag[num2]++;
								diag[num3]++;
								if (l == axis)
								{
									double num4 = 2.0 / (double)(c[num2] + c[num3]) * (double)H;
									array[num2] -= num4;
									array[num3] += num4;
								}
							}
						}
					}
				}
			}
			double num5 = ((IEnumerable<float>)c).Average((Func<float, double>)((float v) => v));
			double[] array2 = new double[num];
			for (int num6 = 0; num6 < num; num6++)
			{
				array2[num6] = (double)((float)(axis switch
				{
					1 => num6 / Nx % Ny, 
					0 => num6 % Nx, 
					_ => num6 / (Nx * Ny), 
				}) * H) / num5;
			}
			double[] array3 = new double[num];
			double[] array4 = new double[num];
			A(array2, array4);
			for (int num7 = 0; num7 < num; num7++)
			{
				array3[num7] = array[num7] - array4[num7];
			}
			double[] array5 = new double[num];
			double[] array6 = new double[num];
			for (int num8 = 0; num8 < num; num8++)
			{
				array5[num8] = array3[num8] / Math.Max(diag[num8], 1.0);
				array6[num8] = array5[num8];
			}
			double num9 = Dot(array3, array5);
			double num10 = Math.Sqrt(Dot(array, array)) + 1E-30;
			for (int num11 = 0; num11 < 2000; num11++)
			{
				EvalCancel.Check();
				A(array6, array4);
				double num12 = num9 / Math.Max(Dot(array6, array4), 1E-300);
				for (int num13 = 0; num13 < num; num13++)
				{
					array2[num13] += num12 * array6[num13];
					array3[num13] -= num12 * array4[num13];
				}
				if (Math.Sqrt(Dot(array3, array3)) < 1E-07 * num10)
				{
					break;
				}
				for (int num14 = 0; num14 < num; num14++)
				{
					array5[num14] = array3[num14] / Math.Max(diag[num14], 1.0);
				}
				double num15 = Dot(array3, array5);
				double num16 = num15 / num9;
				num9 = num15;
				for (int num17 = 0; num17 < num; num17++)
				{
					array6[num17] = array5[num17] + num16 * array6[num17];
				}
			}
			return array2.Select((double v) => (float)v).ToArray();
		}
		void A(double[] v, double[] r)
		{
			Parallel.For(0, Nz, (int z) =>
			{
				for (int m = 0; m < Ny; m++)
				{
					for (int n = 0; n < Nx; n++)
					{
						int num18 = (z * Ny + m) * Nx + n;
						double num19 = diag[num18] * v[num18];
						if (n > 0)
						{
							num19 -= v[num18 - sx];
						}
						if (n < Nx - 1)
						{
							num19 -= v[num18 + sx];
						}
						if (m > 0)
						{
							num19 -= v[num18 - sy];
						}
						if (m < Ny - 1)
						{
							num19 -= v[num18 + sy];
						}
						if (z > 0)
						{
							num19 -= v[num18 - sz];
						}
						if (z < Nz - 1)
						{
							num19 -= v[num18 + sz];
						}
						r[num18] = num19;
					}
				}
			});
		}
		int S(int ax)
		{
			return ax switch
			{
				1 => sy, 
				0 => sx, 
				_ => sz, 
			};
		}
	}

	private static double Dot(double[] a, double[] b)
	{
		double num = 0.0;
		for (int i = 0; i < a.Length; i++)
		{
			num += a[i] * b[i];
		}
		return num;
	}

	public void Sample(Vector3 p, Span<float> o)
	{
		Vector3 vector = (p - Origin) / H;
		int num = Math.Clamp((int)MathF.Floor(vector.X), 0, Nx - 2);
		int num2 = Math.Clamp((int)MathF.Floor(vector.Y), 0, Ny - 2);
		int num3 = Math.Clamp((int)MathF.Floor(vector.Z), 0, Nz - 2);
		float num4 = Math.Clamp(vector.X - (float)num, 0f, 1f);
		float num5 = Math.Clamp(vector.Y - (float)num2, 0f, 1f);
		float num6 = Math.Clamp(vector.Z - (float)num3, 0f, 1f);
		o.Clear();
		for (int i = 0; i < 8; i++)
		{
			int num7 = i & 1;
			int num8 = (i >> 1) & 1;
			int num9 = i >> 2;
			float num10 = ((num7 == 1) ? num4 : (1f - num4)) * ((num8 == 1) ? num5 : (1f - num5)) * ((num9 == 1) ? num6 : (1f - num6));
			int num11 = ((num3 + num9) * Ny + (num2 + num8)) * Nx + (num + num7);
			for (int j = 0; j < 15; j++)
			{
				o[j] += num10 * Data[num11 * 15 + j];
			}
		}
	}

	public static float Level(int type, Vector3 q, out Vector3 grad)
	{
		float x = (float)Math.PI * 2f * q.X;
		float x2 = (float)Math.PI * 2f * q.Y;
		float x3 = (float)Math.PI * 2f * q.Z;
		float num = MathF.Sin(x);
		float num2 = MathF.Cos(x);
		float num3 = MathF.Sin(x2);
		float num4 = MathF.Cos(x2);
		float num5 = MathF.Sin(x3);
		float num6 = MathF.Cos(x3);
		float result;
		float x4;
		float y;
		float z;
		switch (type)
		{
		case 1:
			result = num2 + num4 + num6;
			x4 = 0f - num;
			y = 0f - num3;
			z = 0f - num5;
			break;
		case 2:
			result = num * num3 * num5 + num * num4 * num6 + num2 * num3 * num6 + num2 * num4 * num5;
			x4 = num2 * num3 * num5 + num2 * num4 * num6 - num * num3 * num6 - num * num4 * num5;
			y = num * num4 * num5 - num * num3 * num6 + num2 * num4 * num6 - num2 * num3 * num5;
			z = num * num3 * num6 - num * num4 * num5 - num2 * num3 * num5 + num2 * num4 * num6;
			break;
		case 3:
			result = 3f * (num2 + num4 + num6) + 4f * num2 * num4 * num6;
			x4 = -3f * num - 4f * num * num4 * num6;
			y = -3f * num3 - 4f * num2 * num3 * num6;
			z = -3f * num5 - 4f * num2 * num4 * num5;
			break;
		default:
			result = num * num4 + num3 * num6 + num5 * num2;
			x4 = num2 * num4 - num5 * num;
			y = (0f - num) * num3 + num4 * num6;
			z = (0f - num3) * num5 + num6 * num2;
			break;
		}
		grad = new Vector3(x4, y, z) * ((float)Math.PI * 2f);
		return result;
	}

	public static float Distance(int type, Vector3 q, ReadOnlySpan<float> J)
	{
		float num = Level(type, q, out var grad);
		float num2 = J[0] * grad.X + J[3] * grad.Y + J[6] * grad.Z;
		float num3 = J[1] * grad.X + J[4] * grad.Y + J[7] * grad.Z;
		float num4 = J[2] * grad.X + J[5] * grad.Y + J[8] * grad.Z;
		float x = MathF.Sqrt(num2 * num2 + num3 * num3 + num4 * num4);
		float y = (float)Math.PI / 10f * MathF.Sqrt(J[0] * J[0] + J[4] * J[4] + J[8] * J[8]) / MathF.Sqrt(3f);
		return num / MathF.Max(x, y);
	}

	public float Sheet(Vector3 p)
	{
		Span<float> span = stackalloc float[15];
		Sample(p, span);
		return SheetFrom(span, TypeA, TypeB, MinWall, Mixed);
	}

	public static float SheetFrom(ReadOnlySpan<float> o, int ta, int tb, float minWall, bool mixed)
	{
		Vector3 q = new Vector3(o[0], o[1], o[2]);
		ReadOnlySpan<float> j = o.Slice(3, 9);
		float num = MathF.Max(o[12], minWall);
		float num2 = o[13];
		if (!mixed || num2 <= 0.001f)
		{
			return MathF.Abs(Distance(ta, q, j)) - num / 2f;
		}
		if (num2 >= 0.999f)
		{
			return MathF.Abs(Distance(tb, q, j)) - num / 2f;
		}
		float num3 = MathF.Max(num * (1f - num2), minWall);
		float num4 = MathF.Max(num * num2, minWall);
		float x = MathF.Abs(Distance(ta, q, j)) - num3 / 2f;
		float y = MathF.Abs(Distance(tb, q, j)) - num4 / 2f;
		return MathF.Min(x, y);
	}
}
