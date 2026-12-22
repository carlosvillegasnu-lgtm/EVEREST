using System;
using System.Collections.Generic;
using Everest.Core;

namespace Everest.Geometry;

public sealed class ValidationNode : SimNode
{
	public override string Id => "sim.validate";

	public override string Label => "Validación final";

	public override string Description => "Repite un estudio sobre la pieza final (optimizada, aligerada o con lattice) y comprueba los requisitos. Las condiciones caen en las caras de la pieza nueva que están donde estaban las originales.";

	public override IReadOnlyList<ParamDef> Params => Lista.De<ParamDef>(new ParamDef[2]
	{
		SimNode.MeshSize,
		new ParamDef("convergence", "Comprobar convergencia de malla", ParamKind.Bool, 0.0)
	});

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef[3]
	{
		new PortDef("part", "Pieza final", "part"),
		new PortDef("study", "Estudio", "study"),
		new PortDef("material", "Material equivalente (lattice)", "material", Optional: true)
	});

	public override IReadOnlyList<PortDef> Outputs => Lista.De<PortDef>(new PortDef[2]
	{
		new PortDef("field", "Resultados", "field"),
		new PortDef("report", "Informe", "report")
	});

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		StudySetup studySetup = i.Port<StudySetup>("study");
		object obj = i.Port<object>("part");
		NodeOutputs nodeOutputs = StudyNode.Solve(ctx, studySetup, obj, i.P("convergence") >= 0.5, i.Opt<LatticeMaterial>("material"), i.P("h"));
		double num;
		if (obj is BrepShape brepShape)
		{
			num = brepShape.VolumeMm3;
		}
		else
		{
			num = ((!(obj is Solid solid)) ? 0.0 : solid.VolumeMm3);
		}
		double num2 = num;
		nodeOutputs.Metrics["volume_mm3"] = Math.Round(num2, 1);
		nodeOutputs.Metrics["mass_g"] = Math.Round(num2 / 1000.0 * studySetup.Rho, 2);
		return nodeOutputs;
	}
}
