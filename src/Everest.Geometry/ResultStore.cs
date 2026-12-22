using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Everest.Core;
using PicoGK;

namespace Everest.Geometry;

public sealed class ResultStore(GeometryKernel kernel) : IResultStore
{
	private sealed record Item(string Port, string Kind, JsonElement Data);

	private sealed record Entry(double Ms, Dictionary<string, double> Metrics, List<TraceItem>? Trace, List<Item> Items);

	private sealed record BrepData(string Brep, string Tess, double Volume, Vector3 Min, Vector3 Max, int Faces, bool Valid);

	private sealed record SolidData(string Vdb, string? Source);

	private sealed record FieldData(string Field, string? Vtu);

	private sealed record MaterialData(string Path, Vector3 Origin, float H);

	private sealed record SetupData(string Type, List<StudyCondition> Conditions, List<StudyCase> Cases, Dictionary<string, string> Selected, double E, double Nu, double Rho, double Yield, int Modes, double H, double K, double Cp, double Alpha, Dictionary<string, JsonElement> Extra, SolidData? Solid);

	private const double MinMs = 1500.0;

	private const long MaxBytes = 4294967296L;

	private static readonly JsonSerializerOptions J = new JsonSerializerOptions
	{
		IncludeFields = true
	};

	private readonly object _gate = new object();

	private static readonly Lazy<string> Stamp = new Lazy<string>(() =>
	{
		using IncrementalHash incrementalHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		incrementalHash.AppendData(typeof(ResultStore).Module.ModuleVersionId.ToByteArray());
		incrementalHash.AppendData(typeof(NodeType).Module.ModuleVersionId.ToByteArray());
		string text = Engine.MotorDir();
		if (text != null && Directory.Exists(Path.Combine(text, "everest_engine")))
		{
			foreach (string item in Directory.GetFiles(Path.Combine(text, "everest_engine"), "*.py").Order(StringComparer.Ordinal))
			{
				incrementalHash.AppendData(File.ReadAllBytes(item));
			}
		}
		return Convert.ToHexString(incrementalHash.GetHashAndReset()).Substring(0, 10);
	});

	private string Root => Path.Combine(kernel.WorkDir, "guardados");

	private string Dir(string key)
	{
		return Path.Combine(Root, key + "-" + Stamp.Value);
	}

	public bool Has(string key)
	{
		return File.Exists(Path.Combine(Dir(key), "resultado.json"));
	}

	public void Save(string key, NodeOutputs outputs, IReadOnlyList<TraceItem>? trace, double ms)
	{
		if (ms < 1500.0 || !outputs.Values.Values.All(CanKeep))
		{
			return;
		}
		lock (_gate)
		{
			string text = Dir(key);
			string tmp = text + ".tmp";
			try
			{
				if (Directory.Exists(tmp))
				{
					Directory.Delete(tmp, recursive: true);
				}
				Directory.CreateDirectory(tmp);
				List<Item> items = outputs.Values.Select((KeyValuePair<string, object> kv, int i) =>
				{
					var (kind, value) = Write(tmp, $"{i}", kv.Value);
					return new Item(kv.Key, kind, JsonSerializer.SerializeToElement(value, J));
				}).ToList();
				File.WriteAllText(Path.Combine(tmp, "resultado.json"), JsonSerializer.Serialize(new Entry(ms, outputs.Metrics, trace?.ToList(), items), J));
				if (Directory.Exists(text))
				{
					Directory.Delete(text, recursive: true);
				}
				Directory.Move(tmp, text);
				Prune(text);
			}
			catch (Exception)
			{
				try
				{
					if (Directory.Exists(tmp))
					{
						Directory.Delete(tmp, recursive: true);
					}
				}
				catch
				{
				}
			}
		}
	}

	public StoredResult? Load(string key, EvalContext ctx)
	{
		lock (_gate)
		{
			string text = Dir(key);
			List<object> list = new List<object>();
			try
			{
				string path = Path.Combine(text, "resultado.json");
				if (!File.Exists(path))
				{
					return null;
				}
				Entry entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path), J);
				NodeOutputs nodeOutputs = new NodeOutputs();
				foreach (Item item in entry.Items)
				{
					object obj = Read(text, item.Kind, item.Data, ctx);
					list.Add(obj);
					nodeOutputs.Values[item.Port] = obj;
				}
				foreach (KeyValuePair<string, double> metric in entry.Metrics)
				{
					nodeOutputs.Metrics[metric.Key] = metric.Value;
				}
				Directory.SetLastWriteTimeUtc(text, DateTime.UtcNow);
				return new StoredResult(nodeOutputs, entry.Trace, entry.Ms);
			}
			catch (Exception)
			{
				foreach (object item2 in list)
				{
					(item2 as IDisposable)?.Dispose();
				}
				try
				{
					Directory.Delete(text, recursive: true);
				}
				catch
				{
				}
				return null;
			}
		}
	}

	private void Prune(string keep)
	{
		List<(DirectoryInfo d, long size)> list = (from d in new DirectoryInfo(Root).GetDirectories()
			select (d: d, size: d.EnumerateFiles().Sum((FileInfo f) => f.Length)) into x
			orderby x.d.LastWriteTimeUtc descending
			select x).ToList();
		long num = 0L;
		foreach (var item3 in list)
		{
			DirectoryInfo item = item3.d;
			long item2 = item3.size;
			num += item2;
			if (num > 4294967296L && item.FullName != keep)
			{
				try
				{
					item.Delete(recursive: true);
				}
				catch
				{
				}
			}
		}
	}

	private static bool CanKeep(object v)
	{
		if (v is Solid || v is BrepShape || v is SimField || v is StudyReport || v is StudySetup || v is MachineProfile || v is LatticeMaterial || v is TriSurface)
		{
			return true;
		}
		return false;
	}

	private static string Copy(string dir, string name, string path)
	{
		string text = name + Path.GetExtension(path);
		File.Copy(path, Path.Combine(dir, text), overwrite: true);
		return text;
	}

	private static (string kind, object data) Write(string dir, string n, object v)
	{
		if (!(v is Solid s))
		{
			if (!(v is BrepShape brepShape))
			{
				if (!(v is SimField simField))
				{
					if (!(v is StudyReport item))
					{
						if (!(v is MachineProfile item2))
						{
							if (!(v is LatticeMaterial latticeMaterial))
							{
								if (!(v is TriSurface t))
								{
									if (v is StudySetup studySetup)
									{
										Dictionary<string, string> selected = studySetup.Selected.Select((KeyValuePair<string, TriSurface> kv, int i) => (Key: kv.Key, File: WriteTris(dir, $"{n}s{i}", kv.Value))).ToDictionary(((string Key, string File) x) => x.Key, ((string Key, string File) x) => x.File);
										string type = studySetup.Type;
										List<StudyCondition> conditions = studySetup.Conditions;
										List<StudyCase> cases = studySetup.Cases;
										double e = studySetup.E;
										double nu = studySetup.Nu;
										double rho = studySetup.Rho;
										double yield = studySetup.Yield;
										int modes = studySetup.Modes;
										double h = studySetup.H;
										double k = studySetup.K;
										double cp = studySetup.Cp;
										double alpha = studySetup.Alpha;
										Dictionary<string, JsonElement> extra = studySetup.Extra.ToDictionary((KeyValuePair<string, object> keyValuePair) => keyValuePair.Key, (KeyValuePair<string, object> keyValuePair) => JsonSerializer.SerializeToElement(keyValuePair.Value, keyValuePair.Value.GetType(), J));
										Solid solid = studySetup.Solid;
										return (kind: "study", data: new SetupData(type, conditions, cases, selected, e, nu, rho, yield, modes, h, k, cp, alpha, extra, (solid != null) ? WriteSolid(dir, n + "x", solid) : null));
									}
									throw new NotSupportedException();
								}
								return (kind: "surface", data: WriteTris(dir, n, t));
							}
							return (kind: "material", data: new MaterialData(Copy(dir, n, latticeMaterial.Path), latticeMaterial.Origin, latticeMaterial.H));
						}
						return (kind: "machine", data: item2);
					}
					return (kind: "report", data: item);
				}
				string field = Copy(dir, n, simField.FieldPath);
				string vtuPath = simField.VtuPath;
				return (kind: "field", data: new FieldData(field, (vtuPath != null && File.Exists(vtuPath)) ? Copy(dir, n + "v", vtuPath) : null));
			}
			return (kind: "brep", data: new BrepData(Copy(dir, n, brepShape.Path), Copy(dir, n + "t", brepShape.TessPath), brepShape.VolumeMm3, brepShape.Min, brepShape.Max, brepShape.Faces, brepShape.Valid));
		}
		return (kind: "solid", data: WriteSolid(dir, n, s));
	}

	private static object Read(string dir, string kind, JsonElement d, EvalContext ctx)
	{
		switch (kind)
		{
		case "solid":
			return ReadSolid(dir, D<SolidData>(), ctx);
		case "brep":
		{
			BrepData brepData = D<BrepData>();
			return new BrepShape(P(brepData.Brep), P(brepData.Tess), brepData.Volume, brepData.Min, brepData.Max, brepData.Faces, brepData.Valid);
		}
		case "field":
		{
			FieldData fieldData = D<FieldData>();
			return new SimField(P(fieldData.Field))
			{
				VtuPath = ((fieldData.Vtu == null) ? null : P(fieldData.Vtu))
			};
		}
		case "report":
			return D<StudyReport>();
		case "machine":
			return D<MachineProfile>();
		case "material":
		{
			MaterialData materialData = D<MaterialData>();
			return new LatticeMaterial(P(materialData.Path), materialData.Origin, materialData.H);
		}
		case "surface":
			return ReadTris(P(D<string>()));
		case "study":
		{
			SetupData setupData = D<SetupData>();
			return new StudySetup
			{
				Type = setupData.Type,
				Conditions = setupData.Conditions,
				Cases = setupData.Cases,
				Selected = setupData.Selected.ToDictionary((KeyValuePair<string, string> k) => k.Key, (KeyValuePair<string, string> k) => ReadTris(P(k.Value))),
				E = setupData.E,
				Nu = setupData.Nu,
				Rho = setupData.Rho,
				Yield = setupData.Yield,
				Modes = setupData.Modes,
				H = setupData.H,
				K = setupData.K,
				Cp = setupData.Cp,
				Alpha = setupData.Alpha,
				Extra = setupData.Extra.ToDictionary((KeyValuePair<string, JsonElement> k) => k.Key, (KeyValuePair<string, JsonElement> k) => Plain(k.Value)),
				Solid = (((object)setupData.Solid == null) ? null : ReadSolid(dir, setupData.Solid, ctx))
			};
		}
		default:
			throw new NotSupportedException(kind);
		}
		T D<T>()
		{
			return d.Deserialize<T>(J);
		}
		string P(string f)
		{
			return Path.Combine(dir, f);
		}
	}

	private static object Plain(JsonElement e)
	{
		long value;
		return e.ValueKind switch
		{
			JsonValueKind.Number => (e.TryGetInt64(out value) && !e.GetRawText().Contains('.')) ? ((value > int.MinValue && value < int.MaxValue) ? ((object)(int)value) : ((object)(double)value)) : ((object)e.GetDouble()), 
			JsonValueKind.String => e.GetString(), 
			JsonValueKind.True => true, 
			JsonValueKind.False => false, 
			_ => e.Clone(), 
		};
	}

	private static SolidData WriteSolid(string dir, string n, Solid s)
	{
		using (OpenVdbFile openVdbFile = new OpenVdbFile(s.Voxels.lib))
		{
			openVdbFile.nAdd(s.Voxels, "solid");
			openVdbFile.SaveToFile(Path.Combine(dir, n + ".vdb"));
		}
		string vdb = n + ".vdb";
		TriSurface source = s.Source;
		return new SolidData(vdb, (source != null) ? WriteTris(dir, n + "s", source) : null);
	}

	private static Solid ReadSolid(string dir, SolidData d, EvalContext ctx)
	{
		using OpenVdbFile openVdbFile = new OpenVdbFile(ctx.KernelAs<GeometryKernel>().LibraryFor(float.Parse(ctx.Settings["voxel_mm"], CultureInfo.InvariantCulture)), Path.Combine(dir, d.Vdb));
		return new Solid(openVdbFile.voxGet(0))
		{
			Source = ((d.Source == null) ? null : ReadTris(Path.Combine(dir, d.Source)))
		};
	}

	private static string WriteTris(string dir, string n, TriSurface t)
	{
		using BinaryWriter binaryWriter = new BinaryWriter(File.Create(Path.Combine(dir, n + ".tri")));
		int value = t.A.Length;
		binaryWriter.Write(value);
		Vector3[][] array = new Vector3[3][] { t.A, t.B, t.C };
		foreach (Vector3[] array2 in array)
		{
			binaryWriter.Write(MemoryMarshal.AsBytes(array2.AsSpan()));
		}
		binaryWriter.Write(MemoryMarshal.AsBytes(t.Face.AsSpan()));
		binaryWriter.Write(MemoryMarshal.AsBytes(t.Selected.AsSpan()));
		return n + ".tri";
	}

	private static TriSurface ReadTris(string path)
	{
		BinaryReader r = new BinaryReader(File.OpenRead(path));
		int k;
		try
		{
			k = r.ReadInt32();
			Vector3[] a = Arr<Vector3>();
			Vector3[] b = Arr<Vector3>();
			Vector3[] c = Arr<Vector3>();
			return new TriSurface(a, b, c, Arr<int>(), Arr<bool>());
		}
		finally
		{
			if (r != null)
			{
				((IDisposable)r).Dispose();
			}
		}
		T[] Arr<T>() where T : struct
		{
			T[] array = new T[k];
			r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(array.AsSpan()));
			return array;
		}
	}
}
