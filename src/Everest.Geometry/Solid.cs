using Everest.Core;
using PicoGK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Everest.Geometry;

/// <summary>A solid body held as voxels (implicit / signed distance), with its measured properties.</summary>
public sealed class Solid : IDisposable
{
	public const double MaxSamples = 25000000.0;

    public Voxels Voxels { get; }

    public double VolumeMm3 { get; }

    public Vector3 Min { get; }

    public Vector3 Max { get; }

    /// <summary>The exact tessellation it came from, with B-rep face ids (STEP imports only). Lost by any operation.</summary>
    public TriSurface? Source { get; init; }


    public bool IsEmpty => VolumeMm3 <= 0;

	public Solid(Voxels voxels)
	{
		Voxels = voxels;
		BBox3 bBox = voxels.PkBounds();
		VolumeMm3 = MeasureVolume(voxels);
		if (!bBox.bIsEmpty())
		{
			Vector3 vecMin = bBox.vecMin;
			Vector3 vecMax = bBox.vecMax;
			Min = vecMin;
			Max = vecMax;
		}
		else
		{
			Vector3 vecMax = Vector3.Zero;
			Vector3 vecMin = Vector3.Zero;
			Min = vecMax;
			Max = vecMin;
		}
	}

	public static double MeasureVolume(Voxels v)
	{
		ImageGrayScale img;
		double inv;
		double[] area;
		bool[] read;
		using (Trace.Lib("EVEREST", "medir volumen desde la distancia"))
		{
			v.GetVoxelDimensions(out var _, out var _, out var _, out var nXSize, out var nYSize, out var nZSize);
			if (nXSize <= 0 || nYSize <= 0 || nZSize <= 0)
			{
				return 0.0;
			}
			img = new ImageGrayScale(nXSize, nYSize);
			double num = v.lib.fVoxelSize;
			inv = 1.0 / num;
			int num2 = (int)Math.Max(1.0, Math.Ceiling((double)nXSize * (double)nYSize * (double)nZSize / 25000000.0));
			area = new double[nZSize];
			read = new bool[nZSize];
			List<int> list = new List<int>();
			for (int i = 0; i < nZSize; i += num2)
			{
				list.Add(i);
			}
			if (list[list.Count - 1] != nZSize - 1)
			{
				list.Add(nZSize - 1);
			}
			double num3 = 0.0;
			foreach (int item in list)
			{
				num3 = Math.Max(num3, Read(item));
			}
			for (int j = 0; j + 1 < list.Count; j++)
			{
				int num4 = list[j];
				int num5 = list[j + 1];
				if (num5 - num4 > 1 && Math.Abs(area[num4] - area[num5]) > 0.001 * num3)
				{
					for (int k = num4 + 1; k < num5; k++)
					{
						Read(k);
					}
				}
			}
			double num6 = 0.0;
			for (int l = 0; l + 1 < list.Count; l++)
			{
				int num7 = list[l];
				int num8 = list[l + 1];
				for (int m = num7; m < num8; m++)
				{
					num6 += (read[m] ? area[m] : (area[num7] + (area[num8] - area[num7]) * (double)(m - num7) / (double)(num8 - num7)));
				}
			}
			num6 += area[nZSize - 1];
			return num6 * num * num * num;
		}
		double Read(int z)
		{
			if (read[z])
			{
				return area[z];
			}
			v.PkSlice(z, ref img);
			double num9 = 0.0;
			float[] afValues = img.m_afValues;
			foreach (float num10 in afValues)
			{
				num9 += Math.Clamp(0.5 - (double)num10 * inv, 0.0, 1.0);
			}
			read[z] = true;
			return area[z] = num9;
		}
	}

    public void Dispose() => Voxels.Dispose();
}


/// <summary>Folder of the open project: relative file paths in nodes (examples, moved projects) resolve against it.</summary>
public static class ProjectPaths
{
    public static string Dir { get; set; } = Directory.GetCurrentDirectory();

    public static string Resolve(string path, string what)
    {
        var p = path.Trim().Trim('"');
        if (p.Length == 0) throw new ArgumentException($"Indica {what}");
        if (!Path.IsPathRooted(p)) p = Path.GetFullPath(Path.Combine(Dir, p));
        if (!File.Exists(p)) throw new FileNotFoundException($"No existe el fichero: {p}");
        return p;
    }
}

/// <summary>Owns the PicoGK library. Voxel size is fixed per library, so a new size creates a new library.</summary>
public sealed class GeometryKernel : IDisposable
{
	private readonly object _gate = new object();

	private Library? _lib;

	private readonly Dictionary<float, Library> _libs = new Dictionary<float, Library>();

    public float VoxelMm { get; private set; }

    /// <summary>Where B-rep shapes, meshes and simulation results are written (the project's .everest folder).</summary>
    public string WorkDir { get; set; } = Path.Combine(Path.GetTempPath(), "everest-trabajo");

	public void CleanWork()
	{
		DateTime dateTime = DateTime.UtcNow.AddDays(-1.0);
		string[] array = new string[11]
		{
			"brep", "capas", "cfd", "fea", "material", "openfoam", "proceso", "resultados", "superficie", "topo",
			"topofluido"
		};
		foreach (string path in array)
		{
			string path2 = Path.Combine(WorkDir, path);
			if (!Directory.Exists(path2))
			{
				continue;
			}
			foreach (string item in Directory.EnumerateFiles(path2, "*", SearchOption.AllDirectories))
			{
				try
				{
					if (File.GetLastWriteTimeUtc(item) < dateTime)
					{
						File.Delete(item);
					}
				}
				catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
				{
				}
			}
		}
	}


    public string NewWorkFile(string sub, string ext)
    {
        var dir = Path.Combine(WorkDir, sub);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, Guid.NewGuid().ToString("N")[..12] + ext);
    }

	public Library LibraryFor(float voxelMm)
	{
		lock (_gate)
		{
			if (!_libs.TryGetValue(voxelMm, out Library value))
			{
				value = (_libs[voxelMm] = Trace.Run("PicoGK", "iniciar librería", () => new Library(voxelMm)));
			}
			_lib = value;
			VoxelMm = voxelMm;
			return value;
		}
	}

	public void Dispose()
	{
		lock (_gate)
		{
			foreach (Library value in _libs.Values)
			{
				value.Dispose();
			}
			_libs.Clear();
			_lib = null;
		}
	}
}

