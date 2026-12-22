using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Everest.Geometry;

public static class StudyText
{
	public static List<StudyCondition> ParseConditions(string json)
	{
		List<StudyCondition> list = new List<StudyCondition>();
		if (string.IsNullOrWhiteSpace(json))
		{
			return list;
		}
		using JsonDocument jsonDocument = JsonDocument.Parse(json);
		int num = 0;
		foreach (JsonElement item in jsonDocument.RootElement.EnumerateArray())
		{
			JsonElement c = item;
			num++;
			List<Vector3> list2 = new List<Vector3>();
			if (c.TryGetProperty("seeds", out var value) && value.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement item2 in value.EnumerateArray())
				{
					list2.Add(new Vector3((float)item2[0].GetDouble(), (float)item2[1].GetDouble(), (float)item2[2].GetDouble()));
				}
			}
			List<int> list3 = new List<int>();
			if (c.TryGetProperty("faces", out var value2) && value2.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement item3 in value2.EnumerateArray())
				{
					list3.Add(item3.GetInt32());
				}
			}
			Vector3 vector = Vector3.Zero;
			if (c.TryGetProperty("vector", out var value3) && value3.ValueKind == JsonValueKind.Array && value3.GetArrayLength() == 3)
			{
				vector = new Vector3((float)value3[0].GetDouble(), (float)value3[1].GetDouble(), (float)value3[2].GetDouble());
			}
			string kind = S("kind", "fijo");
			list.Add(new StudyCondition
			{
				Id = S("id", $"c{num}"),
				Name = S("name", $"{StudyCondition.Label(kind)} {num}"),
				Kind = kind,
				Seeds = list2,
				Faces = list3,
				Vector = vector,
				Value = N("value", 0.0),
				Value2 = N("value2", 20.0),
				Dir = S("dir", "vector"),
				Tol = N("tol", 20.0)
			});
			double N(string n, double def)
			{
				if (!c.TryGetProperty(n, out var value4) || value4.ValueKind != JsonValueKind.Number)
				{
					return def;
				}
				return value4.GetDouble();
			}
			string S(string n, string def)
			{
				if (!c.TryGetProperty(n, out var value4) || value4.ValueKind != JsonValueKind.String)
				{
					return def;
				}
				return value4.GetString();
			}
		}
		return list;
	}

	public static List<StudyCase> ParseCases(string json, List<StudyCondition> conds)
	{
		List<StudyCase> list = new List<StudyCase>();
		if (!string.IsNullOrWhiteSpace(json))
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(json);
			foreach (JsonElement item in jsonDocument.RootElement.EnumerateArray())
			{
				List<string> list2 = new List<string>();
				if (item.TryGetProperty("conditions", out var value))
				{
					foreach (JsonElement item2 in value.EnumerateArray())
					{
						list2.Add(item2.GetString());
					}
				}
				list.Add(new StudyCase(item.TryGetProperty("name", out var value2) ? value2.GetString() : $"Caso {list.Count + 1}", (item.TryGetProperty("weight", out var value3) && value3.ValueKind == JsonValueKind.Number) ? value3.GetDouble() : 1.0, list2));
			}
		}
		if (list.Count == 0)
		{
			list.Add(new StudyCase("Caso 1", 1.0, conds.Select((StudyCondition c) => c.Id).ToList()));
		}
		return list;
	}

	public static bool[] Select(TriSurface s, StudyCondition c)
	{
		if (s.Face.Any((int f) => f >= 0))
		{
			HashSet<int> hashSet = new HashSet<int>(c.Faces);
			foreach (Vector3 seed in c.Seeds)
			{
				hashSet.Add(s.Face[Nearest(s, seed)]);
			}
			return s.ByFaces(hashSet);
		}
		if (c.Seeds.Count == 0)
		{
			return new bool[s.A.Length];
		}
		return s.GrowFromSeeds(c.Seeds, c.Tol);
	}

	private static int Nearest(TriSurface s, Vector3 p)
	{
		int result = 0;
		float num = float.MaxValue;
		for (int i = 0; i < s.A.Length; i++)
		{
			float num2 = Vector3.DistanceSquared((s.A[i] + s.B[i] + s.C[i]) / 3f, p);
			if (num2 < num)
			{
				num = num2;
				result = i;
			}
		}
		return result;
	}

	public static (Vector3 normal, Vector3 centroid, double area) Shape(TriSurface s, bool[] sel)
	{
		Vector3 zero = Vector3.Zero;
		Vector3 zero2 = Vector3.Zero;
		double num = 0.0;
		for (int i = 0; i < sel.Length; i++)
		{
			if (sel[i])
			{
				Vector3 vector = Vector3.Cross(s.B[i] - s.A[i], s.C[i] - s.A[i]);
				float num2 = vector.Length() / 2f;
				zero += vector / 2f;
				zero2 += (s.A[i] + s.B[i] + s.C[i]) / 3f * num2;
				num += (double)num2;
			}
		}
		return (normal: (zero.Length() > 0f) ? Vector3.Normalize(zero) : Vector3.UnitZ, centroid: (num > 0.0) ? (zero2 / (float)num) : Vector3.Zero, area: num);
	}

	public static Vector3 Force(StudyCondition c, TriSurface s, bool[] sel)
	{
		if (!(c.Kind == "fuerza") || !(c.Dir == "normal"))
		{
			return c.Vector;
		}
		return -Shape(s, sel).normal * (float)c.Value;
	}
}
