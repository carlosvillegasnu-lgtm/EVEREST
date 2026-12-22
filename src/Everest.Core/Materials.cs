using System;
using System.Collections.Generic;
using System.Linq;

namespace Everest.Core;

/// <param name="E">Young's modulus, MPa. <paramref name="Yield"/>: 0.2 % yield strength, MPa (nominal, as-built/heat-treated
/// values vary: the simulation node lets you override them).</param>
public sealed record Material(string Id, string Name, double Density, string Process, double E = 0.0, double Nu = 0.3, double Yield = 0.0, double K = 0.0, double Cp = 0.0, double Alpha = 0.0);


/// <summary>
/// Common AM alloys with their nominal density (g/cm³, wrought/fully dense values from public datasheets;
/// as-built parts can be slightly lower). Used for mass; it never changes any geometry.
/// </summary>
public static class Materials
{
	public static readonly IReadOnlyList<Material> All = Lista.De<Material>(new Material[8]
	{
		new Material("ti64", "Ti-6Al-4V", 4.43, "LPBF, DED", 113800.0, 0.342, 880.0, 6.7, 526.0, 8.6),
		new Material("in718", "Inconel 718", 8.19, "LPBF, DED", 200000.0, 0.294, 1030.0, 11.4, 435.0, 13.0),
		new Material("in625", "Inconel 625", 8.44, "LPBF, DED", 205000.0, 0.308, 450.0, 9.8, 410.0, 12.8),
		new Material("alsi10mg", "AlSi10Mg", 2.67, "LPBF", 70000.0, 0.33, 230.0, 120.0, 915.0, 21.0),
		new Material("ss316l", "Acero 316L", 7.99, "LPBF, DED", 193000.0, 0.3, 290.0, 16.3, 500.0, 16.0),
		new Material("ph174", "Acero 17-4 PH", 7.8, "LPBF", 197000.0, 0.27, 1000.0, 18.3, 460.0, 10.8),
		new Material("cucrzr", "CuCrZr", 8.9, "LPBF", 120000.0, 0.33, 300.0, 320.0, 385.0, 17.0),
		new Material("grcop42", "GRCop-42", 8.79, "LPBF", 110000.0, 0.33, 200.0, 300.0, 385.0, 17.5)
	});


    public static Material Get(string id) => All.FirstOrDefault(m => m.Id == id)
        ?? throw new ArgumentException($"Material desconocido «{id}» (disponibles: {string.Join(", ", All.Select(m => m.Id))})");


    public static Material For(DesignGraph g) => g.Settings.TryGetValue("material", out var id) ? Get(id) : All[0];
}

