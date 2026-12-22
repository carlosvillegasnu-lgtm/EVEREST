using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Everest.Geometry;

/// <summary>
/// Brings a closed mesh from another tool into Everest as a voxel solid: STL (binary or ASCII), 3MF, or a STEP that the
/// app has tessellated (it keeps each B-rep face, so faces can be picked exactly). The file's hash is part of the cache
/// key: when the file changes, the node and everything downstream recompute.
/// </summary>
public sealed class ImportMeshNode : SolidNode
{

    public override int Version => 2;

    public override string Id => "geo.import_mesh";

    public override string Label => "Importar archivo";

    public override string Category => "Conectores";

    public override string Description => "Lee un STL, 3MF o STEP (en mm). Los STEP conservan sus caras para elegirlas en el visor. Si el fichero cambia, se recalcula.";

    public override IReadOnlyList<ParamDef> Params =>
    [
        new("path", "Fichero", ParamKind.Text, 0, Help: "Ruta completa del .stl, .3mf o del STEP convertido", DefaultText: ""),
        new("scale", "Escala", ParamKind.Number, 1, 0.0001),
    ];


    static string Resolve(NodeInputs i)
    {
        return ProjectPaths.Resolve(i.T("path"), "la ruta del fichero");
    }


    public override string ExtraKey(NodeInputs i)
    {
        var p = Resolve(i);
        var h = SHA256.HashData(File.ReadAllBytes(p));
        if (File.Exists(p + ".faces.json")) h = SHA256.HashData([.. h, .. File.ReadAllBytes(p + ".faces.json")]);
        return Convert.ToHexString(h)[..16];
    }

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Library libSet = SolidNode.Lib(ctx);
		TriangleSoup triangleSoup = MeshReaders.Read(Resolve(i), (float)i.P("scale"));
		using Mesh mesh = new Mesh(libSet);
		for (int j = 0; j < triangleSoup.A.Length; j++)
		{
			mesh.nAddTriangle(in triangleSoup.A[j], in triangleSoup.B[j], in triangleSoup.C[j]);
		}
		Voxels v = new Voxels(libSet);
		v.PkRenderMesh(mesh);
		int[] face = triangleSoup.Face;
		TriSurface triSurface = ((face != null && face.Any((int x) => x >= 0)) ? new TriSurface(triangleSoup.A, triangleSoup.B, triangleSoup.C, face, new bool[triangleSoup.A.Length]) : null);
		NodeOutputs nodeOutputs = SolidNode.Result(v, triSurface);
		nodeOutputs.Metrics["triangles"] = triangleSoup.A.Length;
		if (triSurface != null)
		{
			nodeOutputs.Metrics["brep_faces"] = triSurface.Face.Max() + 1;
		}
		return nodeOutputs;
	}
}

