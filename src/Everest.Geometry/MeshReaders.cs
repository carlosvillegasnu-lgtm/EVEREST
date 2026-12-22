using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace Everest.Geometry;

/// <summary>A triangle soup read from a file, optionally with the B-rep face of each triangle.</summary>
public sealed record TriangleSoup(Vector3[] A, Vector3[] B, Vector3[] C, int[]? Face);

/// <summary>Readers for STL (binary and ASCII) and 3MF. STEP is tessellated in the app (OpenCascade) and arrives as
/// a binary STL with a <c>.faces.json</c> file next to it that keeps the B-rep face of every triangle.</summary>
public static class MeshReaders
{
    public static TriangleSoup Read(string path, float scale)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var soup = ext switch
        {
            ".stl" => ReadStl(path),
            ".3mf" => Read3mf(path),
            ".stp" or ".step" => throw new NotSupportedException("Los STEP se importan con el botón «Importar archivo»: la app los convierte con OpenCascade y guarda la malla con sus caras"),
            _ => throw new NotSupportedException($"Formato no soportado: {ext} (STL, 3MF o STEP)"),
        };
        var faces = ReadFaces(path, soup.A.Length) ?? soup.Face;
        if (Math.Abs(scale - 1) > 1e-9)
            soup = soup with { A = soup.A.Select(v => v * scale).ToArray(), B = soup.B.Select(v => v * scale).ToArray(), C = soup.C.Select(v => v * scale).ToArray() };
        return soup with { Face = faces };
    }

    /// <summary>Sidecar written on STEP import: {"ranges":[[first,last],…]} where the index is the face id.</summary>
    static int[]? ReadFaces(string path, int count)
    {
        var side = path + ".faces.json";
        if (!File.Exists(side)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(side));
        var face = Enumerable.Repeat(-1, count).ToArray();
        int id = 0;
        foreach (var r in doc.RootElement.GetProperty("ranges").EnumerateArray())
        {
            int a = r[0].GetInt32(), b = r[1].GetInt32();
            for (int t = Math.Max(0, a); t <= Math.Min(count - 1, b); t++) face[t] = id;
            id++;
        }
        return face;
    }

    public static TriangleSoup ReadStl(string path)
    {
        var bytes = File.ReadAllBytes(path);
        // Binary if the size matches the triangle count; some binary files still start with "solid"
        if (bytes.Length >= 84)
        {
            uint n = BitConverter.ToUInt32(bytes, 80);
            if (84 + 50L * n == bytes.Length) return Binary(bytes, (int)n);
        }
        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 512)).TrimStart();
        if (head.StartsWith("solid", StringComparison.OrdinalIgnoreCase) && head.Contains("facet", StringComparison.OrdinalIgnoreCase))
            return Ascii(Encoding.ASCII.GetString(bytes));
        // binary with extra bytes at the end (some exporters pad the file): read the triangles it declares
        if (bytes.Length >= 84)
        {
            uint n = BitConverter.ToUInt32(bytes, 80);
            if (n > 0 && 84 + 50L * n <= bytes.Length) return Binary(bytes, (int)n);
        }
        throw new InvalidDataException("El STL no es válido (ni binario ni ASCII)");
    }

    static TriangleSoup Binary(byte[] b, int n)
    {
        var A = new Vector3[n]; var B = new Vector3[n]; var C = new Vector3[n];
        Vector3 V(int o) => new(BitConverter.ToSingle(b, o), BitConverter.ToSingle(b, o + 4), BitConverter.ToSingle(b, o + 8));
        for (int i = 0; i < n; i++)
        {
            int o = 84 + 50 * i + 12;
            A[i] = V(o); B[i] = V(o + 12); C[i] = V(o + 24);
        }
        return new TriangleSoup(A, B, C, null);
    }

    static TriangleSoup Ascii(string text)
    {
        var v = new List<Vector3>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            v.Add(new Vector3(F(p[1]), F(p[2]), F(p[3])));
        }
        if (v.Count == 0 || v.Count % 3 != 0) throw new InvalidDataException("El STL ASCII no tiene triángulos completos");
        int n = v.Count / 3;
        return new TriangleSoup(Enumerable.Range(0, n).Select(i => v[3 * i]).ToArray(),
            Enumerable.Range(0, n).Select(i => v[3 * i + 1]).ToArray(), Enumerable.Range(0, n).Select(i => v[3 * i + 2]).ToArray(), null);
    }

    static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>3MF core: every mesh object placed by its build items (with their transforms), converted to mm.</summary>
    public static TriangleSoup Read3mf(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".model", StringComparison.OrdinalIgnoreCase) && e.FullName.StartsWith("3D/", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("El 3MF no contiene 3D/3dmodel.model");
        var doc = new XmlDocument();
        using (var s = entry.Open()) doc.Load(s);
        var root = doc.DocumentElement!;
        float unit = root.GetAttribute("unit") switch
        {
            "micron" => 0.001f, "centimeter" => 10, "inch" => 25.4f, "foot" => 304.8f, "meter" => 1000, _ => 1,
        };
        var objects = new Dictionary<string, XmlElement>();
        foreach (XmlElement o in root.GetElementsByTagName("object")) objects[o.GetAttribute("id")] = o;
        var A = new List<Vector3>(); var B = new List<Vector3>(); var C = new List<Vector3>();

        void AddObject(XmlElement o, Matrix4x4 m, int depth)
        {
            if (depth > 16) return;
            foreach (XmlNode child in o.ChildNodes)
            {
                if (child is not XmlElement el) continue;
                if (el.LocalName == "mesh")
                {
                    var verts = new List<Vector3>();
                    foreach (XmlElement v in el.GetElementsByTagName("vertex"))
                        verts.Add(Vector3.Transform(new Vector3(F(v.GetAttribute("x")), F(v.GetAttribute("y")), F(v.GetAttribute("z"))), m) * unit);
                    foreach (XmlElement t in el.GetElementsByTagName("triangle"))
                    {
                        A.Add(verts[int.Parse(t.GetAttribute("v1"))]); B.Add(verts[int.Parse(t.GetAttribute("v2"))]); C.Add(verts[int.Parse(t.GetAttribute("v3"))]);
                    }
                }
                else if (el.LocalName == "components")
                    foreach (XmlElement c in el.GetElementsByTagName("component"))
                        if (objects.TryGetValue(c.GetAttribute("objectid"), out var sub)) AddObject(sub, Transform(c) * m, depth + 1);
            }
        }

        var items = root.GetElementsByTagName("item");
        if (items.Count == 0) foreach (var o in objects.Values) AddObject(o, Matrix4x4.Identity, 0);
        foreach (XmlElement it in items)
            if (objects.TryGetValue(it.GetAttribute("objectid"), out var o)) AddObject(o, Transform(it), 0);
        if (A.Count == 0) throw new InvalidDataException("El 3MF no tiene triángulos");
        return new TriangleSoup(A.ToArray(), B.ToArray(), C.ToArray(), null);
    }

    /// <summary>3MF transform "m00 m01 m02 m10 m11 m12 m20 m21 m22 m30 m31 m32" (row vectors, like System.Numerics).</summary>
    static Matrix4x4 Transform(XmlElement el)
    {
        var t = el.GetAttribute("transform");
        if (string.IsNullOrWhiteSpace(t)) return Matrix4x4.Identity;
        var f = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(F).ToArray();
        if (f.Length != 12) return Matrix4x4.Identity;
        return new Matrix4x4(f[0], f[1], f[2], 0, f[3], f[4], f[5], 0, f[6], f[7], f[8], 0, f[9], f[10], f[11], 1);
    }
}
