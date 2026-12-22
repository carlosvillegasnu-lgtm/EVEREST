using System;
using System.Collections.Generic;
using System.Linq;

namespace Everest.Core;

public sealed record SetEngineOp(string Node, string Engine) : GraphOp
{
	public override string Apply(DesignGraph g, NodeRegistry reg)
	{
		NodeInstance nodeInstance = g.Get(Node);
		string engine = Engine;
		if ((!(engine == "exacto") && !(engine == "voxel")) || 1 == 0)
		{
			throw new ArgumentException("El motor debe ser «exacto» o «voxel»");
		}
		if ((reg.EngineOf(nodeInstance.Type) ?? throw new ArgumentException("«" + reg.Get(nodeInstance.Type).Label + "» solo existe en un motor")) == Engine)
		{
			return "'" + Node + "' ya es " + Engine;
		}
		List<(NodeInstance, string, Dictionary<string, double>, Dictionary<string, string>)> list = g.Nodes.Select((NodeInstance x) => (x: x, Type: x.Type, Params: x.Params, Texts: x.Texts)).ToList();
		List<Link> links = g.Links.ToList();
		try
		{
			Switch(g, reg, Node, reg.Twin(nodeInstance.Type));
		}
		catch
		{
			foreach (var item5 in list)
			{
				NodeInstance item = item5.Item1;
				string item2 = item5.Item2;
				Dictionary<string, double> item3 = item5.Item3;
				Dictionary<string, string> item4 = item5.Item4;
				NodeInstance nodeInstance2 = item;
				NodeInstance nodeInstance3 = item;
				engine = item2;
				Dictionary<string, double> dictionary = item3;
				Dictionary<string, string> texts = item4;
				nodeInstance2.Type = engine;
				nodeInstance3.Params = dictionary;
				item.Texts = texts;
			}
			g.Links = links;
			throw;
		}
		return "'" + Node + "' pasa a " + ((Engine == "voxel") ? "vóxel" : "exacto");
	}

	internal static void Switch(DesignGraph g, NodeRegistry reg, string id, string typeId)
	{
		NodeInstance n = g.Get(id);
		NodeType t = reg.Get(typeId);
		n.Type = typeId;
		n.Params = t.Params.Where((ParamDef p) => p.Kind != ParamKind.Text).ToDictionary((ParamDef p) => p.Name, (ParamDef p) => (!n.Params.TryGetValue(p.Name, out var value)) ? p.Default : value);
		Dictionary<string, string> dictionary = t.Params.Where((ParamDef p) => p.Kind == ParamKind.Text).ToDictionary((ParamDef p) => p.Name, (ParamDef p) => n.Texts?.GetValueOrDefault(p.Name) ?? p.DefaultText ?? "");
		n.Texts = ((dictionary.Count > 0) ? dictionary : null);
		g.Links = g.Links.Where((Link link) => link.ToNode != id || t.Inputs.Any((PortDef p) => p.Name == link.ToPort)).ToList();
		foreach (Link l in g.Links.Where((Link link) => link.ToNode == id).ToList())
		{
			NodeType nodeType = reg.Get(g.Get(l.FromNode).Type);
			PortDef portDef = nodeType.Outputs.First((PortDef p) => p.Name == l.FromPort);
			PortDef portDef2 = t.Inputs.First((PortDef p) => p.Name == l.ToPort);
			if (!PortTypes.CanFeed(portDef.DataType, portDef2.DataType))
			{
				string text = reg.Twin(nodeType.Id);
				if (text == null || !PortTypes.CanFeed(reg.Get(text).Outputs.First((PortDef p) => p.Name == l.FromPort).DataType, portDef2.DataType))
				{
					throw new ArgumentException($"No puede ser exacto: la entrada «{portDef2.Label}» viene de «{nodeType.Label}», que trabaja en vóxel");
				}
				Switch(g, reg, l.FromNode, text);
			}
		}
		foreach (Link l2 in g.Links.Where((Link link) => link.FromNode == id).ToList())
		{
			NodeType nodeType2 = reg.Get(g.Get(l2.ToNode).Type);
			PortDef portDef3 = t.Outputs.First((PortDef p) => p.Name == l2.FromPort);
			PortDef portDef4 = nodeType2.Inputs.FirstOrDefault((PortDef p) => p.Name == l2.ToPort);
			if ((object)portDef4 == null || PortTypes.CanFeed(portDef3.DataType, portDef4.DataType))
			{
				continue;
			}
			string text2 = reg.Twin(nodeType2.Id);
			if (text2 != null)
			{
				PortDef portDef5 = reg.Get(text2).Inputs.FirstOrDefault((PortDef p) => p.Name == l2.ToPort);
				if ((object)portDef5 != null && PortTypes.CanFeed(portDef3.DataType, portDef5.DataType))
				{
					Switch(g, reg, l2.ToNode, text2);
					continue;
				}
			}
			throw new ArgumentException("«" + nodeType2.Label + "» necesita un sólido exacto y depende de este nodo");
		}
	}
}
