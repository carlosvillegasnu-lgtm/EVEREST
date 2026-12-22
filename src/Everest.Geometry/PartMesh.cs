using System;
using System.Collections.Generic;
using System.Numerics;
using Everest.Core;
using PicoGK;

namespace Everest.Geometry;

public sealed class PartMesh
{
	public Vector3[] V = Array.Empty<Vector3>();

	public int[] T = Array.Empty<int>();

	public Vector3[] N = Array.Empty<Vector3>();

	public float[] A = Array.Empty<float>();

	private float _bx;

	private float _by;

	private float _bs;

	private int _bnx;

	private int _bny;

	private int[] _bStart = Array.Empty<int>();

	private int[] _bTris = Array.Empty<int>();

	public int Tris => T.Length / 3;

	public static PartMesh From(Mesh m)
	{
		using (Trace.Lib("EVEREST", "soportes: soldar la malla de la pieza"))
		{
			PartMesh partMesh = new PartMesh();
			Dictionary<(long, long, long), int> map = new Dictionary<(long, long, long), int>();
			List<Vector3> verts = new List<Vector3>();
			List<int> list = new List<int>();
			for (int i = 0; i < m.nTriangleCount(); i++)
			{
				m.GetTriangle(i, out var vecA, out var vecB, out var vecC);
				int num = Weld(vecA);
				int num2 = Weld(vecB);
				int num3 = Weld(vecC);
				if (num != num2 && num2 != num3 && num != num3)
				{
					list.Add(num);
					list.Add(num2);
					list.Add(num3);
				}
			}
			partMesh.V = verts.ToArray();
			partMesh.T = list.ToArray();
			int tris = partMesh.Tris;
			partMesh.N = new Vector3[tris];
			partMesh.A = new float[tris];
			for (int j = 0; j < tris; j++)
			{
				Vector3 vector = Vector3.Cross(partMesh.V[partMesh.T[3 * j + 1]] - partMesh.V[partMesh.T[3 * j]], partMesh.V[partMesh.T[3 * j + 2]] - partMesh.V[partMesh.T[3 * j]]);
				float num4 = vector.Length();
				partMesh.A[j] = num4 / 2f;
				partMesh.N[j] = ((num4 > 0f) ? (vector / num4) : Vector3.Zero);
			}
			partMesh.Index();
			return partMesh;
			int Weld(Vector3 p)
			{
				(long, long, long) key = ((long)MathF.Round(p.X * 10000f), (long)MathF.Round(p.Y * 10000f), (long)MathF.Round(p.Z * 10000f));
				if (!map.TryGetValue(key, out var value))
				{
					value = verts.Count;
					verts.Add(p);
					map[key] = value;
				}
				return value;
			}
		}
	}

	public Vector3[] SmoothNormals()
	{
		Vector3[] array = new Vector3[V.Length];
		for (int i = 0; i < Tris; i++)
		{
			for (int j = 0; j < 3; j++)
			{
				array[T[3 * i + j]] += N[i] * A[i];
			}
		}
		Vector3[] array2 = new Vector3[Tris];
		for (int k = 0; k < Tris; k++)
		{
			Vector3 value = array[T[3 * k]] + array[T[3 * k + 1]] + array[T[3 * k + 2]];
			array2[k] = ((value.LengthSquared() > 0f) ? Vector3.Normalize(value) : N[k]);
		}
		return array2;
	}

	private void Index()
	{
		Vector2 value = new Vector2(float.MaxValue);
		Vector2 value2 = new Vector2(float.MinValue);
		Vector3[] v = V;
		for (int i = 0; i < v.Length; i++)
		{
			Vector3 vector = v[i];
			value = Vector2.Min(value, new Vector2(vector.X, vector.Y));
			value2 = Vector2.Max(value2, new Vector2(vector.X, vector.Y));
		}
		float num = Math.Max((value2.X - value.X) * (value2.Y - value.Y), 1E-06f);
		_bs = Math.Max(0.5f, MathF.Sqrt(num / (float)Math.Max(1, Tris / 4)));
		_bx = value.X;
		_by = value.Y;
		_bnx = Math.Max(1, (int)((value2.X - value.X) / _bs) + 1);
		_bny = Math.Max(1, (int)((value2.Y - value.Y) / _bs) + 1);
		int[] array = new int[_bnx * _bny + 1];
		List<(int, int)> list = new List<(int, int)>();
		for (int j = 0; j < Tris; j++)
		{
			Vector3 vector2 = V[T[3 * j]];
			Vector3 vector3 = V[T[3 * j + 1]];
			Vector3 vector4 = V[T[3 * j + 2]];
			int num2 = Cx(Math.Min(vector2.X, Math.Min(vector3.X, vector4.X)));
			int num3 = Cx(Math.Max(vector2.X, Math.Max(vector3.X, vector4.X)));
			int num4 = Cy(Math.Min(vector2.Y, Math.Min(vector3.Y, vector4.Y)));
			int num5 = Cy(Math.Max(vector2.Y, Math.Max(vector3.Y, vector4.Y)));
			for (int k = num4; k <= num5; k++)
			{
				for (int l = num2; l <= num3; l++)
				{
					list.Add((k * _bnx + l, j));
				}
			}
		}
		foreach (var item2 in list)
		{
			int item = item2.Item1;
			array[item + 1]++;
		}
		for (int m = 0; m < _bnx * _bny; m++)
		{
			array[m + 1] += array[m];
		}
		_bStart = (int[])array.Clone();
		_bTris = new int[list.Count];
		int[] array2 = (int[])array.Clone();
		foreach (var (num6, num7) in list)
		{
			_bTris[array2[num6]++] = num7;
		}
	}

	private int Cx(float x)
	{
		return Math.Clamp((int)((x - _bx) / _bs), 0, _bnx - 1);
	}

	private int Cy(float y)
	{
		return Math.Clamp((int)((y - _by) / _bs), 0, _bny - 1);
	}

	public float ZAt(int k, float x, float y)
	{
		Vector3 vector = V[T[3 * k]];
		Vector3 vector2 = V[T[3 * k + 1]];
		Vector3 vector3 = V[T[3 * k + 2]];
		float num = (vector2.Y - vector3.Y) * (vector.X - vector3.X) + (vector3.X - vector2.X) * (vector.Y - vector3.Y);
		if (MathF.Abs(num) < 1E-12f)
		{
			return float.NaN;
		}
		float num2 = ((vector2.Y - vector3.Y) * (x - vector3.X) + (vector3.X - vector2.X) * (y - vector3.Y)) / num;
		float num3 = ((vector3.Y - vector.Y) * (x - vector3.X) + (vector.X - vector3.X) * (y - vector3.Y)) / num;
		float num4 = 1f - num2 - num3;
		if (num2 < -1E-05f || num3 < -1E-05f || num4 < -1E-05f)
		{
			return float.NaN;
		}
		return num2 * vector.Z + num3 * vector2.Z + num4 * vector3.Z;
	}

	public float LandingBelow(float x, float y, float z)
	{
		if (x < _bx || y < _by)
		{
			return float.NegativeInfinity;
		}
		int num = (int)((x - _bx) / _bs);
		int num2 = (int)((y - _by) / _bs);
		if (num >= _bnx || num2 >= _bny)
		{
			return float.NegativeInfinity;
		}
		int num3 = num2 * _bnx + num;
		float num4 = float.NegativeInfinity;
		for (int i = _bStart[num3]; i < _bStart[num3 + 1]; i++)
		{
			int num5 = _bTris[i];
			if (!(N[num5].Z <= 0.02f))
			{
				float num6 = ZAt(num5, x, y);
				if (!float.IsNaN(num6) && num6 < z - 0.001f && num6 > num4)
				{
					num4 = num6;
				}
			}
		}
		return num4;
	}
}
