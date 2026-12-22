using System.Collections.Generic;
using Everest.Core;

namespace Everest.Geometry;

public sealed class BrepSphereNode : BrepNode
{
	public override string Id => "brep.sphere";

	public override string Label => "Esfera";

	public override string Description => "Esfera centrada en (x, y, z).";

	public override IReadOnlyList<ParamDef> Params => Lista.De<ParamDef>(new ParamDef[4]
	{
		new ParamDef("d", "Diámetro", ParamKind.Length, 20.0, 0.01),
		BrepNode.X,
		BrepNode.Y,
		BrepNode.Z
	});

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		return BrepNode.Run(ctx, "brep.sphere", new Dictionary<string, object>
		{
			["d"] = i.P("d"),
			["x"] = i.P("x"),
			["y"] = i.P("y"),
			["z"] = i.P("z")
		});
	}
}
