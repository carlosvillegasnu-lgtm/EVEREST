using System.Collections.Generic;
using Everest.Core;

namespace Everest.Geometry;

public sealed class BrepRepeatNode(NodeType voxel, string id) : BrepNode
{
	public override string Id => id;

	public override string Label => voxel.Label;

	public override string Description => voxel.Description;

	public override IReadOnlyList<ParamDef> Params => voxel.Params;

	public override IReadOnlyList<PortDef> Inputs => Lista.De<PortDef>(new PortDef("in", "Sólido exacto", "brep"));

	public override NodeOutputs Evaluate(EvalContext ctx, NodeInputs i)
	{
		Dictionary<string, object> dictionary = new Dictionary<string, object> { ["shape"] = i.Port<BrepShape>("in").Path };
		foreach (ParamDef item in Params)
		{
			string name = item.Name;
			object value;
			if (item.Kind == ParamKind.Text)
			{
				value = ((i.T(item.Name) == "") ? (item.DefaultText ?? "") : i.T(item.Name));
			}
			else
			{
				value = ((item.Kind == ParamKind.Bool) ? ((object)(i.P(item.Name) >= 0.5)) : ((object)i.P(item.Name)));
			}
			dictionary[name] = value;
		}
		return BrepNode.Run(ctx, id, dictionary);
	}
}
