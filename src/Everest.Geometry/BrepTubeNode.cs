using System;
using System.Collections.Generic;
using Everest.Core;

namespace Everest.Geometry;

public sealed class BrepTubeNode : BrepNode
{
	public override string Id => "brep.tube";

	public override string Label => "Tubo";

	public override string Description => "Tubo a lo largo de Z: diámetro exterior, espesor de pared y longitud, con la base en (x, y, z).";

	public override IReadOnlyList<ParamDef> Params => Lista.De<ParamDef>(new ParamDef[6]
	{
		new ParamDef("d", "Diámetro exterior", ParamKind.Length, 20.0, 0.01),
		new ParamDef("wall", "Pared", ParamKind.Length, 1.0, 0.01),
		new ParamDef("h", "Longitud", ParamKind.Length, 50.0, 0.01),
		BrepNode.X,
		BrepNode.Y,
		BrepNode.Z
	});

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		if (i.P("wall") >= i.P("d") / 2.0)
		{
			throw new ArgumentException($"La pared ({i.P("wall")} mm) debe ser menor que el radio ({i.P("d") / 2.0} mm)");
		}
		return BrepNode.Run(ctx, "brep.tube", new Dictionary<string, object>
		{
			["d"] = i.P("d"),
			["wall"] = i.P("wall"),
			["h"] = i.P("h"),
			["x"] = i.P("x"),
			["y"] = i.P("y"),
			["z"] = i.P("z")
		});
	}
}
