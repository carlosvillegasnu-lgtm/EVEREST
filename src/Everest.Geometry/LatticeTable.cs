using System;
using System.Collections.Generic;

namespace Everest.Geometry;

public static class LatticeTable
{
	public sealed record Cell(double C, double N, double A, double B);

	public static readonly Dictionary<string, Cell> Cells = new Dictionary<string, Cell>
	{
		["gyroid"] = new Cell(0.609, 1.36, 3.29, -3.536),
		["diamond"] = new Cell(0.675, 1.304, 3.942, -4.661),
		["schwarz_p"] = new Cell(0.671, 1.68, 2.336, -0.85),
		["neovius"] = new Cell(0.818, 1.351, 3.553, -1.72)
	};

	public static Cell Of(string type)
	{
		if (!Cells.TryGetValue(type, out Cell value))
		{
			return Cells["gyroid"];
		}
		return value;
	}

	public static double Density(string type, double tOverC)
	{
		Cell cell = Of(type);
		return Math.Clamp(cell.A * tOverC + cell.B * tOverC * tOverC, 0.0, 1.0);
	}

	public static double Stiffness(string type, double rho)
	{
		Cell cell = Of(type);
		if (!(rho <= 0.0))
		{
			return Math.Min(1.0, cell.C * Math.Pow(rho, cell.N));
		}
		return 0.0;
	}
}
