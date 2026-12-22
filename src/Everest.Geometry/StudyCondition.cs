using System.Collections.Generic;
using System.Numerics;

namespace Everest.Geometry;

public sealed class StudyCondition
{
	public string Id { get; init; } = "";

	public string Name { get; init; } = "";

	public string Kind { get; init; } = "fijo";

	public List<Vector3> Seeds { get; init; } = new List<Vector3>();

	public List<int> Faces { get; init; } = new List<int>();

	public Vector3 Vector { get; init; }

	public double Value { get; init; }

	public double Value2 { get; init; } = 20.0;

	public string Dir { get; init; } = "vector";

	public double Tol { get; init; } = 20.0;

	public bool NeedsFaces
	{
		get
		{
			string kind = Kind;
			bool flag = ((kind == "gravedad" || kind == "calor_volumen") ? true : false);
			return !flag;
		}
	}

	public bool IsSupport
	{
		get
		{
			string kind = Kind;
			if (kind == "fijo" || kind == "rodillo")
			{
				return true;
			}
			return false;
		}
	}

	public bool IsLoad
	{
		get
		{
			switch (Kind)
			{
			case "fuerza":
			case "presion":
			case "gravedad":
				return true;
			default:
				return false;
			}
		}
	}

	public bool IsThermal
	{
		get
		{
			switch (Kind)
			{
			case "temperatura":
			case "flujo":
			case "conveccion":
			case "calor_volumen":
				return true;
			default:
				return false;
			}
		}
	}

	public bool IsThermalAnchor
	{
		get
		{
			string kind = Kind;
			if (kind == "temperatura" || kind == "conveccion")
			{
				return true;
			}
			return false;
		}
	}

	public static string Label(string kind)
	{
		return kind switch
		{
			"fijo" => "Apoyo fijo", 
			"rodillo" => "Apoyo deslizante", 
			"fuerza" => "Fuerza", 
			"presion" => "Presión", 
			"gravedad" => "Gravedad / aceleración", 
			"temperatura" => "Temperatura", 
			"flujo" => "Calor entrante", 
			"conveccion" => "Convección", 
			"calor_volumen" => "Calor generado", 
			"entrada" => "Entrada", 
			"salida" => "Salida", 
			_ => kind, 
		};
	}
}
