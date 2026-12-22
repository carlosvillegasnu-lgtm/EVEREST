using System.Collections.Generic;

namespace Everest.Core;

public sealed record StoredResult(NodeOutputs Outputs, IReadOnlyList<TraceItem>? Trace, double Ms);
