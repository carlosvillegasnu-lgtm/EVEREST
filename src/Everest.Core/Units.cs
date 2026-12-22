using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Everest.Core;

/// <summary>Kind of a node parameter. Values are stored in canonical units: mm for lengths, degrees for angles.</summary>
public enum ParamKind { Length, Angle, Number, Integer, Bool, Text }

public static class Units
{
	private static readonly Dictionary<string, double> LengthToMm = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
	{
		["mm"] = 1.0,
		["cm"] = 10.0,
		["m"] = 1000.0,
		["um"] = 0.001,
		["µm"] = 0.001,
		["in"] = 25.4,
		["\""] = 25.4
	};

	private static readonly Dictionary<string, double> AngleToDeg = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
	{
		["deg"] = 1.0,
		["°"] = 1.0,
		["rad"] = 180.0 / Math.PI
	};


    public static string CanonicalUnit(ParamKind kind) => kind switch
    {
        ParamKind.Length => "mm",
        ParamKind.Angle => "deg",
        _ => "",
    };

	public static double Parse(JsonElement value, ParamKind kind)
	{
		return value.ValueKind switch
		{
			JsonValueKind.Number => value.GetDouble(), 
			JsonValueKind.True => 1.0, 
			JsonValueKind.False => 0.0, 
			JsonValueKind.String => Parse(value.GetString() ?? "", kind), 
			_ => throw new FormatException($"Valor no válido: {value}"), 
		};
	}

	public static double Parse(string text, ParamKind kind)
	{
		string text2 = text.Trim().Replace(',', '.');
		if (kind == ParamKind.Bool)
		{
			bool flag;
			switch (text2)
			{
			case "true":
			case "sí":
			case "si":
			case "yes":
			case "1":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				return 1.0;
			}
			switch (text2)
			{
			case "false":
			case "no":
			case "0":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (flag)
			{
				return 0.0;
			}
			throw new FormatException("Booleano no válido: '" + text + "'");
		}
		int num = 0;
		while (true)
		{
			bool flag2 = num < text2.Length;
			bool flag;
			if (flag2)
			{
				flag = char.IsDigit(text2[num]);
				if (!flag)
				{
					bool flag3;
					switch (text2[num])
					{
					case '+':
					case '-':
					case '.':
					case 'E':
					case 'e':
						flag3 = true;
						break;
					default:
						flag3 = false;
						break;
					}
					flag = flag3;
				}
				flag2 = flag;
			}
			if (!flag2)
			{
				break;
			}
			char c = text2[num];
			flag = ((c == 'E' || c == 'e') ? true : false);
			flag2 = flag;
			if (flag2)
			{
				bool flag3 = num + 1 >= text2.Length;
				if (!flag3)
				{
					bool flag4 = char.IsDigit(text2[num + 1]);
					if (!flag4)
					{
						char c2 = text2[num + 1];
						bool flag5 = ((c2 == '+' || c2 == '-') ? true : false);
						flag4 = flag5;
					}
					flag3 = !flag4;
				}
				flag2 = flag3;
			}
			if (flag2)
			{
				break;
			}
			num++;
		}
		if (num == 0 || !double.TryParse(text2.Substring(0, num), NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
		{
			throw new FormatException("Número no válido: '" + text + "'");
		}
		string text3 = text2.Substring(num).Trim();
		if (text3.Length == 0)
		{
			return result;
		}
		Dictionary<string, double> dictionary = kind switch
		{
			ParamKind.Length => LengthToMm, 
			ParamKind.Angle => AngleToDeg, 
			_ => throw new FormatException("Este parámetro no lleva unidades: '" + text + "'"), 
		};
		if (!dictionary.TryGetValue(text3, out var value))
		{
			throw new FormatException($"Unidad desconocida '{text3}' (válidas: {string.Join(", ", dictionary.Keys)})");
		}
		return result * value;
	}


    public static string Format(double value, ParamKind kind)
    {
        var n = value.ToString("0.####", CultureInfo.InvariantCulture);
        var u = CanonicalUnit(kind);
        return u.Length == 0 ? n : $"{n} {u}";
    }
}

