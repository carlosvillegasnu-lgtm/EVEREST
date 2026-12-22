using System.Collections.Generic;

namespace Everest.Geometry;

public sealed class StudySetup
{
	public const string PortType = "study";

	public string Type { get; init; } = "estatica";

	public List<StudyCondition> Conditions { get; init; } = new List<StudyCondition>();

	public List<StudyCase> Cases { get; init; } = new List<StudyCase>();

	public Dictionary<string, TriSurface> Selected { get; init; } = new Dictionary<string, TriSurface>();

	public double E { get; init; }

	public double Nu { get; init; }

	public double Rho { get; init; }

	public double Yield { get; init; }

	public int Modes { get; init; } = 6;

	public double H { get; init; }

	public double K { get; init; }

	public double Cp { get; init; }

	public double Alpha { get; init; }

	public Dictionary<string, object> Extra { get; init; } = new Dictionary<string, object>();

	public Solid? Solid { get; set; }
}
