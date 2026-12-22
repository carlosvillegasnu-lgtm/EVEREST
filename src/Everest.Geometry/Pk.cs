using Everest.Core;
using PicoGK;

namespace Everest.Geometry;

public static class Pk
{
	private const string L = "PicoGK";

	public static Voxels PkOffset(this Voxels v, float mm)
	{
		return Trace.Run("PicoGK", "offset", () => v.voxOffset(mm));
	}

	public static Voxels PkTripleOffset(this Voxels v, float mm)
	{
		return Trace.Run("PicoGK", "redondeo (triple offset)", () => v.voxTripleOffset(mm));
	}

	public static Voxels PkSubtract(this Voxels v, Voxels o)
	{
		return Trace.Run("PicoGK", "booleana resta", () => v.voxBoolSubtract(in o));
	}

	public static Voxels PkUnion(this Voxels v, Voxels o)
	{
		return Trace.Run("PicoGK", "booleana unión", () => v.voxBoolAdd(in o));
	}

	public static Voxels PkIntersect(this Voxels v, Voxels o)
	{
		return Trace.Run("PicoGK", "booleana intersección", () => v.voxBoolIntersect(in o));
	}

	public static Voxels PkIntersectImplicit(this Voxels v, IImplicit f)
	{
		return Trace.Run("PicoGK", "intersección con campo", () => v.voxIntersectImplicit(in f));
	}

	public static Voxels PkDuplicate(this Voxels v)
	{
		return Trace.Run("PicoGK", "copiar vóxeles", () => v.voxDuplicate());
	}

	public static void PkAdd(this Voxels v, Voxels o)
	{
		Trace.Run("PicoGK", "booleana unión", () =>
		{
			v.BoolAdd(in o);
		});
	}

	public static void PkSubtractInPlace(this Voxels v, Voxels o)
	{
		Trace.Run("PicoGK", "booleana resta", () =>
		{
			v.BoolSubtract(in o);
		});
	}

	public static void PkRenderMesh(this Voxels v, Mesh m)
	{
		Trace.Run("PicoGK", "voxelizar malla", () =>
		{
			v.RenderMesh(in m);
		});
	}

	public static void PkRenderLattice(this Voxels v, Lattice l)
	{
		Trace.Run("PicoGK", "voxelizar barras", () =>
		{
			v.RenderLattice(in l);
		});
	}

	public static void PkRenderImplicit(this Voxels v, IImplicit f, BBox3 box)
	{
		Trace.Run("PicoGK", "voxelizar campo implícito", () =>
		{
			v.RenderImplicit(in f, in box);
		});
	}

	public static Mesh PkMesh(this Voxels v)
	{
		return Trace.Run("PicoGK", "malla de superficie (vóxeles → triángulos)", () => v.mshAsMesh());
	}

	public static BBox3 PkBounds(this Voxels v)
	{
		return Trace.Run("PicoGK", "caja envolvente", () => v.oCalculateBoundingBox());
	}

	public static void PkSaveStl(this Mesh m, string path)
	{
		Trace.Run("PicoGK", "escribir STL", () =>
		{
			m.SaveToStlFile(path);
		});
	}

	public static void PkSlice(this Voxels v, int z, ref ImageGrayScale img, Voxels.ESliceMode mode = Voxels.ESliceMode.SignedDistance)
	{
		using (Trace.Lib("PicoGK", "leer corte de distancias"))
		{
			v.GetVoxelSlice(in z, ref img, mode);
		}
	}

	public static Voxels Implicit(Library lib, IImplicit f, BBox3 box)
	{
		return Trace.Run("PicoGK", "voxelizar campo implícito", () => new Voxels(lib, in f, in box));
	}
}
