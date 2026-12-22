using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Everest.Core;

namespace Everest.Geometry;

public static class ViewMesh
{
	public const int LightTriangles = 700000;

	public static (float[] pos, uint[] idx, int[]? faces) Read(byte[] b)
	{
		int num = (int)BitConverter.ToUInt32(b, 0);
		int num2 = (int)BitConverter.ToUInt32(b, 4);
		float[] item = MemoryMarshal.Cast<byte, float>(b.AsSpan(8, num * 12)).ToArray();
		uint[] item2 = MemoryMarshal.Cast<byte, uint>(b.AsSpan(8 + num * 12, num2 * 12)).ToArray();
		int num3 = 8 + num * 12 + num2 * 12;
		int[] item3 = ((b.Length >= num3 + num2 * 4) ? MemoryMarshal.Cast<byte, int>(b.AsSpan(num3, num2 * 4)).ToArray() : null);
		return (pos: item, idx: item2, faces: item3);
	}

	public static (float[] pos, uint[] idx, int[]? faces) Simplify(float[] pos, uint[] idx, int[]? faces, int target)
	{
		using (Trace.Lib("EVEREST", $"simplificar para el visor ({idx.Length / 3:N0} → ~{target:N0} triángulos)"))
		{
			int num = pos.Length / 3;
			int num2 = idx.Length / 3;
			if (num2 <= target)
			{
				return (pos: pos, idx: idx, faces: faces);
			}
			Vector3 vector = new Vector3(float.MaxValue);
			Vector3 value = new Vector3(float.MinValue);
			for (int i = 0; i < num; i++)
			{
				Vector3 value2 = new Vector3(pos[3 * i], pos[3 * i + 1], pos[3 * i + 2]);
				vector = Vector3.Min(vector, value2);
				value = Vector3.Max(value, value2);
			}
			Vector3[] array = new Vector3[num];
			for (int j = 0; j < num2; j++)
			{
				uint num3 = idx[3 * j];
				uint num4 = idx[3 * j + 1];
				uint num5 = idx[3 * j + 2];
				Vector3 vector2 = Vector3.Cross(P(pos, num4) - P(pos, num3), P(pos, num5) - P(pos, num3));
				array[num3] += vector2;
				array[num4] += vector2;
				array[num5] += vector2;
			}
			double num6 = 0.0;
			for (int k = 0; k < num2; k++)
			{
				num6 += (double)(Vector3.Cross(P(pos, idx[3 * k + 1]) - P(pos, idx[3 * k]), P(pos, idx[3 * k + 2]) - P(pos, idx[3 * k])).Length() / 2f);
			}
			float num7 = (float)Math.Sqrt(num6 / ((double)target / 2.0)) * 0.9f;
			for (int l = 0; l < 6; l++)
			{
				var (item, array2, item2) = Cluster(pos, idx, faces, array, vector, num7);
				if ((double)(array2.Length / 3) <= (double)target * 1.25 || l == 5)
				{
					return (pos: item, idx: array2, faces: item2);
				}
				num7 *= 1.3f;
			}
			return (pos: pos, idx: idx, faces: faces);
		}
	}

	private static Vector3 P(float[] p, uint i)
	{
		return new Vector3(p[3 * i], p[3 * i + 1], p[3 * i + 2]);
	}

	private static int DirBin(Vector3 n)
	{
		float num = n.Length();
		if (num == 0f)
		{
			return 0;
		}
		n /= num;
		return q(n.X) * 9 + q(n.Y) * 3 + q(n.Z);
		static int q(float x)
		{
			if (!(x > 0.38f))
			{
				return (!(x < -0.38f)) ? 1 : 0;
			}
			return 2;
		}
	}

	private static (float[] pos, uint[] idx, int[]? faces) Cluster(float[] pos, uint[] idx, int[]? faces, Vector3[] vn, Vector3 lo, float cell)
	{
		int num = pos.Length / 3;
		Dictionary<long, int> dictionary = new Dictionary<long, int>(num / 4);
		int[] array = new int[num];
		List<Vector3> list = new List<Vector3>();
		List<int> list2 = new List<int>();
		for (int i = 0; i < num; i++)
		{
			Vector3 vector = P(pos, (uint)i);
			long num2 = (long)((vector.X - lo.X) / cell);
			long num3 = (long)((vector.Y - lo.Y) / cell);
			long num4 = (long)((vector.Z - lo.Z) / cell);
			long key = ((num2 * 1000003 + num3) * 1000033 + num4) * 32 + DirBin(vn[i]);
			if (!dictionary.TryGetValue(key, out var value))
			{
				value = (dictionary[key] = list.Count);
				list.Add(Vector3.Zero);
				list2.Add(0);
			}
			array[i] = value;
			list[value] += vector;
			list2[value]++;
		}
		float[] array2 = new float[list.Count * 3];
		for (int j = 0; j < list.Count; j++)
		{
			Vector3 vector2 = list[j] / list2[j];
			array2[3 * j] = vector2.X;
			array2[3 * j + 1] = vector2.Y;
			array2[3 * j + 2] = vector2.Z;
		}
		List<uint> list3 = new List<uint>(idx.Length / 3);
		List<int> list4 = ((faces == null) ? null : new List<int>(faces.Length / 3));
		HashSet<(int, int, int)> hashSet = new HashSet<(int, int, int)>();
		for (int k = 0; k < idx.Length / 3; k++)
		{
			int num5 = array[idx[3 * k]];
			int num6 = array[idx[3 * k + 1]];
			int num7 = array[idx[3 * k + 2]];
			if (num5 != num6 && num6 != num7 && num5 != num7)
			{
				(int, int, int) item;
				if (num5 < num6 && num5 < num7)
				{
					item = (num5, num6, num7);
				}
				else
				{
					item = ((num6 < num7) ? (num6, num7, num5) : (num7, num5, num6));
				}
				if (hashSet.Add(item))
				{
					list3.Add((uint)num5);
					list3.Add((uint)num6);
					list3.Add((uint)num7);
					list4?.Add(faces[k]);
				}
			}
		}
		return (pos: array2, idx: list3.ToArray(), faces: list4?.ToArray());
	}

	public static byte[] Quantized(float[] pos, uint[] idx, int[]? faces)
	{
		int num = pos.Length / 3;
		int num2 = idx.Length / 3;
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		for (int i = 0; i < num; i++)
		{
			Vector3 value = P(pos, (uint)i);
			vector = Vector3.Min(vector, value);
			vector2 = Vector3.Max(vector2, value);
		}
		if (num == 0)
		{
			vector = (vector2 = Vector3.Zero);
		}
		Vector3 vector3 = Vector3.Max(vector2 - vector, new Vector3(1E-06f));
		int num3 = (num * 6 + 3) / 4 * 4;
		byte[] array = new byte[40 + num3 + num2 * 12 + ((faces != null) ? (num2 * 4) : 0)];
		"EVQ1"u8.CopyTo(array);
		BitConverter.TryWriteBytes(array.AsSpan(4), (uint)num);
		BitConverter.TryWriteBytes(array.AsSpan(8), (uint)num2);
		BitConverter.TryWriteBytes(array.AsSpan(12), (faces != null) ? 1u : 0u);
		Span<float> span = MemoryMarshal.Cast<byte, float>(array.AsSpan(16, 24));
		span[0] = vector.X;
		span[1] = vector.Y;
		span[2] = vector.Z;
		span[3] = vector3.X;
		span[4] = vector3.Y;
		span[5] = vector3.Z;
		Span<ushort> span2 = MemoryMarshal.Cast<byte, ushort>(array.AsSpan(40, num * 6));
		for (int j = 0; j < num; j++)
		{
			span2[3 * j] = (ushort)Math.Round((pos[3 * j] - vector.X) / vector3.X * 65535f);
			span2[3 * j + 1] = (ushort)Math.Round((pos[3 * j + 1] - vector.Y) / vector3.Y * 65535f);
			span2[3 * j + 2] = (ushort)Math.Round((pos[3 * j + 2] - vector.Z) / vector3.Z * 65535f);
		}
		int num4 = 40 + num3;
		MemoryMarshal.Cast<uint, byte>(idx.AsSpan()).CopyTo(array.AsSpan(num4));
		if (faces != null)
		{
			MemoryMarshal.Cast<int, byte>(faces.AsSpan()).CopyTo(array.AsSpan(num4 + num2 * 12));
		}
		return array;
	}

	public static byte[] ForViewer(byte[] plain, bool full, out int triangles, out int shownTriangles, float[]? cornerNormals = null)
	{
		(float[] pos, uint[] idx, int[]? faces) tuple = Read(plain);
		float[] pos = tuple.pos;
		uint[] array = tuple.idx;
		int[] faces = tuple.faces;
		triangles = array.Length / 3;
		if (!full && triangles > 700000)
		{
			(pos, array, faces) = Simplify(pos, array, faces, 700000);
		}
		shownTriangles = array.Length / 3;
		byte[] array2 = Quantized(pos, array, faces);
		if (cornerNormals == null || shownTriangles != triangles || cornerNormals.Length != 9 * triangles)
		{
			return array2;
		}
		byte[] array3 = new byte[array2.Length + 18 * triangles];
		array2.CopyTo(array3, 0);
		BitConverter.TryWriteBytes(array3.AsSpan(12), BitConverter.ToUInt32(array2, 12) | 2);
		Span<short> span = MemoryMarshal.Cast<byte, short>(array3.AsSpan(array2.Length));
		for (int i = 0; i < cornerNormals.Length; i++)
		{
			span[i] = (short)Math.Round(Math.Clamp(cornerNormals[i], -1f, 1f) * 32767f);
		}
		return array3;
	}
}
