using PicoGK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;

namespace Everest.Geometry;

/// <summary>Converts a solid to a compact binary mesh for the viewer: [u32 vertexCount][u32 triCount][f32 xyz…][u32 abc…].</summary>
public static class MeshExport
{
	public static byte[] ToBinary(Solid solid)
	{
		using Mesh mesh = solid.Voxels.PkMesh();
		int num = mesh.nVertexCount();
		int num2 = mesh.nTriangleCount();
		byte[] array = new byte[8 + num * 12 + num2 * 12];
		BitConverter.TryWriteBytes(array.AsSpan(0), (uint)num);
		BitConverter.TryWriteBytes(array.AsSpan(4), (uint)num2);
		Span<float> span = MemoryMarshal.Cast<byte, float>(array.AsSpan(8, num * 12));
		for (int i = 0; i < num; i++)
		{
			Vector3 vector = mesh.vecVertexAt(i);
			span[3 * i] = vector.X;
			span[3 * i + 1] = vector.Y;
			span[3 * i + 2] = vector.Z;
		}
		Span<uint> span2 = MemoryMarshal.Cast<byte, uint>(array.AsSpan(8 + num * 12, num2 * 12));
		for (int j = 0; j < num2; j++)
		{
			Triangle triangle = mesh.oTriangleAt(j);
			span2[3 * j] = (uint)triangle.A;
			span2[3 * j + 1] = (uint)triangle.B;
			span2[3 * j + 2] = (uint)triangle.C;
		}
		return array;
	}


    /// <summary>
    /// Triangles of a surface (all, or the selected ones) as an indexed mesh. Vertices are shared within a B-rep face and
    /// split between faces, so the viewer shades each face smoothly and keeps the edges between faces sharp.
    /// </summary>
    public static byte[] ToBinary(TriSurface s, bool all = false, bool faces = false)
    {
        var map = new Dictionary<(float, float, float, int), uint>();
        var verts = new List<System.Numerics.Vector3>();
        var idx = new List<uint>();
        uint V(System.Numerics.Vector3 v, int face)
        {
            var key = (v.X, v.Y, v.Z, face);
            if (!map.TryGetValue(key, out var id)) { id = (uint)verts.Count; map[key] = id; verts.Add(v); }
            return id;
        }
        for (int i = 0; i < s.A.Length; i++)
        {
            if (!all && !s.Selected[i]) continue;
            idx.Add(V(s.A[i], s.Face[i])); idx.Add(V(s.B[i], s.Face[i])); idx.Add(V(s.C[i], s.Face[i]));
        }
        int nv = verts.Count, nt = idx.Count / 3;
        // optional trailer: the B-rep face of each triangle, so the viewer can highlight and pick whole faces
        var faceIds = faces && s.Face.Any(f => f >= 0) ? Enumerable.Range(0, s.A.Length).Where(i => all || s.Selected[i]).Select(i => s.Face[i]).ToArray() : null;
        var bytes = new byte[8 + nv * 12 + nt * 12 + (faceIds is null ? 0 : nt * 4)];
        if (faceIds is not null) System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(bytes.AsSpan(8 + nv * 12 + nt * 12, nt * 4)).Fill(0);
        if (faceIds is not null) faceIds.CopyTo(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(bytes.AsSpan(8 + nv * 12 + nt * 12, nt * 4)));
        BitConverter.TryWriteBytes(bytes.AsSpan(0), (uint)nv);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), (uint)nt);
        var pos = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan(8, nv * 12));
        for (int k = 0; k < nv; k++) { pos[3 * k] = verts[k].X; pos[3 * k + 1] = verts[k].Y; pos[3 * k + 2] = verts[k].Z; }
        var ix = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(bytes.AsSpan(8 + nv * 12, nt * 12));
        for (int k = 0; k < idx.Count; k++) ix[k] = idx[k];
        return bytes;
    }


    /// <summary>3MF core: a zip with the model in millimetres, one object, the material named as a base material.</summary>
    public static void Save3mf(Solid solid, string path, string name, string material) => Save3mf([(solid, name)], path, material);

	public static void Save3mf(IReadOnlyList<(Solid solid, string name)> objects, string path, string material)
	{
		CultureInfo invariantCulture = CultureInfo.InvariantCulture;
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<model unit=\"millimeter\" xml:lang=\"es-ES\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\">\n");
		stringBuilder.Append(" <metadata name=\"Application\">EVEREST</metadata>\n <resources>\n");
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder3 = stringBuilder2;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(79, 1, stringBuilder2);
		handler.AppendLiteral("  <basematerials id=\"1\"><base name=\"");
		handler.AppendFormatted(SecurityElement.Escape(material));
		handler.AppendLiteral("\" displaycolor=\"#B8B8B8\"/></basematerials>\n");
		stringBuilder3.Append(ref handler);
		int num = 2;
		foreach (var (solid, str) in objects)
		{
			using Mesh mesh = solid.Voxels.PkMesh();
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder4 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(82, 2, stringBuilder2);
			handler.AppendLiteral("  <object id=\"");
			handler.AppendFormatted(num++);
			handler.AppendLiteral("\" type=\"model\" name=\"");
			handler.AppendFormatted(SecurityElement.Escape(str));
			handler.AppendLiteral("\" pid=\"1\" pindex=\"0\">\n   <mesh>\n    <vertices>\n");
			stringBuilder4.Append(ref handler);
			for (int i = 0; i < mesh.nVertexCount(); i++)
			{
				Vector3 vector = mesh.vecVertexAt(i);
				stringBuilder.Append("     <vertex x=\"").Append(vector.X.ToString("R", invariantCulture)).Append("\" y=\"")
					.Append(vector.Y.ToString("R", invariantCulture))
					.Append("\" z=\"")
					.Append(vector.Z.ToString("R", invariantCulture))
					.Append("\"/>\n");
			}
			stringBuilder.Append("    </vertices>\n    <triangles>\n");
			for (int j = 0; j < mesh.nTriangleCount(); j++)
			{
				Triangle triangle = mesh.oTriangleAt(j);
				stringBuilder.Append("     <triangle v1=\"").Append(triangle.A).Append("\" v2=\"")
					.Append(triangle.B)
					.Append("\" v3=\"")
					.Append(triangle.C)
					.Append("\"/>\n");
			}
			stringBuilder.Append("    </triangles>\n   </mesh>\n  </object>\n");
		}
		stringBuilder.Append(" </resources>\n <build>\n");
		for (int k = 2; k < num; k++)
		{
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder5 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(22, 1, stringBuilder2);
			handler.AppendLiteral("  <item objectid=\"");
			handler.AppendFormatted(k);
			handler.AppendLiteral("\"/>\n");
			stringBuilder5.Append(ref handler);
		}
		stringBuilder.Append(" </build>\n</model>\n");
		if (File.Exists(path))
		{
			File.Delete(path);
		}
		ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
		try
		{
			Entry("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\"/></Types>");
			Entry("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\"/></Relationships>");
			Entry("3D/3dmodel.model", stringBuilder.ToString());
		}
		finally
		{
			if (zip != null)
			{
				((IDisposable)zip).Dispose();
			}
		}
		void Entry(string n, string text)
		{
			using StreamWriter streamWriter = new StreamWriter(zip.CreateEntry(n, CompressionLevel.Optimal).Open());
			streamWriter.Write(text);
		}
	}

	public static void SaveStl(IReadOnlyList<Solid> bodies, string path)
	{
		List<Mesh> list = bodies.Select((Solid b) => b.Voxels.PkMesh()).ToList();
		try
		{
			using BinaryWriter binaryWriter = new BinaryWriter(File.Create(path));
			binaryWriter.Write(new byte[80]);
			binaryWriter.Write((uint)list.Sum((Mesh m) => m.nTriangleCount()));
			foreach (Mesh item in list)
			{
				for (int num = 0; num < item.nTriangleCount(); num++)
				{
					item.GetTriangle(num, out var vecA, out var vecB, out var vecC);
					Vector3 vector = Vector3.Cross(vecB - vecA, vecC - vecA);
					vector = ((vector.LengthSquared() > 0f) ? Vector3.Normalize(vector) : vector);
					Vector3[] array = new Vector3[4] { vector, vecA, vecB, vecC };
					for (int num2 = 0; num2 < array.Length; num2++)
					{
						Vector3 vector2 = array[num2];
						binaryWriter.Write(vector2.X);
						binaryWriter.Write(vector2.Y);
						binaryWriter.Write(vector2.Z);
					}
					binaryWriter.Write((ushort)0);
				}
			}
		}
		finally
		{
			foreach (Mesh item2 in list)
			{
				item2.Dispose();
			}
		}
	}

	public static byte[] ToBinary(BuildPlate b)
	{
		List<float> list = new List<float>();
		List<uint> list2 = new List<uint>();
		List<int> list3 = new List<int>();
		SupportSet supports = b.Supports;
		if (supports != null)
		{
			PartMesh part = supports.Part;
			Vector3[] v = part.V;
			for (int i = 0; i < v.Length; i++)
			{
				Vector3 vector = v[i];
				list.Add(vector.X);
				list.Add(vector.Y);
				list.Add(vector.Z);
			}
			for (int j = 0; j < part.Tris; j++)
			{
				list2.Add((uint)part.T[3 * j]);
				list2.Add((uint)part.T[3 * j + 1]);
				list2.Add((uint)part.T[3 * j + 2]);
				list3.Add((supports.PartRegion[j] >= 0) ? (-(supports.PartRegion[j] + 1)) : 0);
			}
			(List<Vector3> v, List<int> region) tuple = supports.ViewMesh(b.Parts.Voxels.lib);
			List<Vector3> item = tuple.v;
			List<int> item2 = tuple.region;
			uint num = (uint)(list.Count / 3);
			foreach (Vector3 item3 in item)
			{
				list.Add(item3.X);
				list.Add(item3.Y);
				list.Add(item3.Z);
			}
			for (int k = 0; k < item2.Count; k++)
			{
				list2.Add(num + (uint)(3 * k));
				list2.Add(num + (uint)(3 * k + 1));
				list2.Add(num + (uint)(3 * k + 2));
				list3.Add(item2[k] + 1);
			}
		}
		else
		{
			using Mesh mesh = b.Parts.Voxels.PkMesh();
			for (int l = 0; l < mesh.nVertexCount(); l++)
			{
				Vector3 vector2 = mesh.vecVertexAt(l);
				list.Add(vector2.X);
				list.Add(vector2.Y);
				list.Add(vector2.Z);
			}
			for (int m = 0; m < mesh.nTriangleCount(); m++)
			{
				Triangle triangle = mesh.oTriangleAt(m);
				list2.Add((uint)triangle.A);
				list2.Add((uint)triangle.B);
				list2.Add((uint)triangle.C);
				list3.Add(0);
			}
		}
		int num2 = list.Count / 3;
		int num3 = list2.Count / 3;
		byte[] array = new byte[8 + num2 * 12 + num3 * 12 + num3 * 4];
		BitConverter.TryWriteBytes(array.AsSpan(0), (uint)num2);
		BitConverter.TryWriteBytes(array.AsSpan(4), (uint)num3);
		MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list)).CopyTo(array.AsSpan(8));
		MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list2)).CopyTo(array.AsSpan(8 + num2 * 12));
		MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list3)).CopyTo(array.AsSpan(8 + num2 * 12 + num3 * 12));
		return array;
	}

	public static void SaveBuild(BuildPlate b, string path, string format, string material)
	{
		List<(string, List<Vector3>)> list = new List<(string, List<Vector3>)>();
		List<Vector3> list2 = new List<Vector3>();
		using (Mesh mesh = b.Parts.Voxels.PkMesh())
		{
			for (int i = 0; i < mesh.nTriangleCount(); i++)
			{
				mesh.GetTriangle(i, out var vecA, out var vecB, out var vecC);
				list2.Add(vecA);
				list2.Add(vecB);
				list2.Add(vecC);
			}
		}
		list.Add(("piezas", list2));
		SupportSet supports = b.Supports;
		if (supports != null)
		{
			list.Add(("soportes", supports.ExportTriangles()));
		}
		if (format == "3mf")
		{
			Save3mfTriangles(list, path, material);
			return;
		}
		using BinaryWriter binaryWriter = new BinaryWriter(File.Create(path));
		binaryWriter.Write(new byte[80]);
		binaryWriter.Write((uint)(list.Sum(((string name, List<Vector3> tris) x) => x.tris.Count) / 3));
		foreach (var item2 in list)
		{
			List<Vector3> item = item2.Item2;
			for (int num = 0; num + 2 < item.Count; num += 3)
			{
				Vector3 vector = Vector3.Cross(item[num + 1] - item[num], item[num + 2] - item[num]);
				vector = ((vector.LengthSquared() > 0f) ? Vector3.Normalize(vector) : vector);
				Vector3[] array = new Vector3[4]
				{
					vector,
					item[num],
					item[num + 1],
					item[num + 2]
				};
				for (int num2 = 0; num2 < array.Length; num2++)
				{
					Vector3 vector2 = array[num2];
					binaryWriter.Write(vector2.X);
					binaryWriter.Write(vector2.Y);
					binaryWriter.Write(vector2.Z);
				}
				binaryWriter.Write((ushort)0);
			}
		}
	}

	private static void Save3mfTriangles(List<(string name, List<Vector3> tris)> bodies, string path, string material)
	{
		CultureInfo invariantCulture = CultureInfo.InvariantCulture;
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<model unit=\"millimeter\" xml:lang=\"es-ES\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\">\n");
		stringBuilder.Append(" <metadata name=\"Application\">EVEREST</metadata>\n <resources>\n");
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder3 = stringBuilder2;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(79, 1, stringBuilder2);
		handler.AppendLiteral("  <basematerials id=\"1\"><base name=\"");
		handler.AppendFormatted(SecurityElement.Escape(material));
		handler.AppendLiteral("\" displaycolor=\"#B8B8B8\"/></basematerials>\n");
		stringBuilder3.Append(ref handler);
		int num = 2;
		foreach (var body in bodies)
		{
			string item = body.name;
			List<Vector3> item2 = body.tris;
			Dictionary<(float, float, float), int> dictionary = new Dictionary<(float, float, float), int>();
			List<Vector3> list = new List<Vector3>();
			List<int> list2 = new List<int>();
			foreach (Vector3 item3 in item2)
			{
				(float, float, float) key = (item3.X, item3.Y, item3.Z);
				if (!dictionary.TryGetValue(key, out var value))
				{
					value = list.Count;
					list.Add(item3);
					dictionary[key] = value;
				}
				list2.Add(value);
			}
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder4 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(82, 2, stringBuilder2);
			handler.AppendLiteral("  <object id=\"");
			handler.AppendFormatted(num++);
			handler.AppendLiteral("\" type=\"model\" name=\"");
			handler.AppendFormatted(SecurityElement.Escape(item));
			handler.AppendLiteral("\" pid=\"1\" pindex=\"0\">\n   <mesh>\n    <vertices>\n");
			stringBuilder4.Append(ref handler);
			foreach (Vector3 item4 in list)
			{
				stringBuilder.Append("     <vertex x=\"").Append(item4.X.ToString("R", invariantCulture)).Append("\" y=\"")
					.Append(item4.Y.ToString("R", invariantCulture))
					.Append("\" z=\"")
					.Append(item4.Z.ToString("R", invariantCulture))
					.Append("\"/>\n");
			}
			stringBuilder.Append("    </vertices>\n    <triangles>\n");
			for (int i = 0; i + 2 < list2.Count; i += 3)
			{
				if (list2[i] != list2[i + 1] && list2[i + 1] != list2[i + 2] && list2[i] != list2[i + 2])
				{
					stringBuilder.Append("     <triangle v1=\"").Append(list2[i]).Append("\" v2=\"")
						.Append(list2[i + 1])
						.Append("\" v3=\"")
						.Append(list2[i + 2])
						.Append("\"/>\n");
				}
			}
			stringBuilder.Append("    </triangles>\n   </mesh>\n  </object>\n");
		}
		stringBuilder.Append(" </resources>\n <build>\n");
		for (int j = 2; j < num; j++)
		{
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder5 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(22, 1, stringBuilder2);
			handler.AppendLiteral("  <item objectid=\"");
			handler.AppendFormatted(j);
			handler.AppendLiteral("\"/>\n");
			stringBuilder5.Append(ref handler);
		}
		stringBuilder.Append(" </build>\n</model>\n");
		if (File.Exists(path))
		{
			File.Delete(path);
		}
		ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
		try
		{
			Entry("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\"/></Types>");
			Entry("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Target=\"/3D/3dmodel.model\" Id=\"rel0\" Type=\"http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel\"/></Relationships>");
			Entry("3D/3dmodel.model", stringBuilder.ToString());
		}
		finally
		{
			if (zip != null)
			{
				((IDisposable)zip).Dispose();
			}
		}
		void Entry(string n, string text)
		{
			using StreamWriter streamWriter = new StreamWriter(zip.CreateEntry(n, CompressionLevel.Optimal).Open());
			streamWriter.Write(text);
		}
	}

	public static void SaveStl(TriSurface s, string path)
	{
		using BinaryWriter binaryWriter = new BinaryWriter(File.Create(path));
		binaryWriter.Write(new byte[80]);
		binaryWriter.Write((uint)s.A.Length);
		for (int i = 0; i < s.A.Length; i++)
		{
			Vector3[] array = new Vector3[4]
			{
				s.N[i],
				s.A[i],
				s.B[i],
				s.C[i]
			};
			for (int j = 0; j < array.Length; j++)
			{
				Vector3 vector = array[j];
				binaryWriter.Write(vector.X);
				binaryWriter.Write(vector.Y);
				binaryWriter.Write(vector.Z);
			}
			binaryWriter.Write((ushort)0);
		}
	}

	public static void SaveStl(Solid solid, string path)
	{
		using Mesh m = solid.Voxels.PkMesh();
		m.PkSaveStl(path);
	}
}

