using System.Collections.Generic;

namespace Everest.Core;

public interface IResultStore
{
	bool Has(string key);

	StoredResult? Load(string key, EvalContext ctx);

	void Save(string key, NodeOutputs outputs, IReadOnlyList<TraceItem>? trace, double ms);
}
