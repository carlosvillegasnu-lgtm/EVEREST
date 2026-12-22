using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Everest.Geometry;

public static class EvfWriter
{
	public static void Write(string path, Vector3[] pts, int[] tris, Dictionary<string, float[]> scalars)
	{
		using BinaryWriter binaryWriter = new BinaryWriter(File.Create(path));
		binaryWriter.Write("EVF1"u8.ToArray());
		binaryWriter.Write((uint)pts.Length);
		binaryWriter.Write((uint)(tris.Length / 3));
		binaryWriter.Write((uint)scalars.Count);
		for (int i = 0; i < pts.Length; i++)
		{
			Vector3 vector = pts[i];
			binaryWriter.Write(vector.X);
			binaryWriter.Write(vector.Y);
			binaryWriter.Write(vector.Z);
		}
		foreach (int value in tris)
		{
			binaryWriter.Write((uint)value);
		}
		foreach (KeyValuePair<string, float[]> scalar in scalars)
		{
			scalar.Deconstruct(out var key, out var value2);
			string s = key;
			float[] array = value2;
			byte[] bytes = Encoding.UTF8.GetBytes(s);
			binaryWriter.Write((ushort)bytes.Length);
			binaryWriter.Write(bytes);
			binaryWriter.Write((byte)1);
			value2 = array;
			foreach (float value3 in value2)
			{
				binaryWriter.Write(value3);
			}
		}
	}
}
