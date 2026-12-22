using System;
using System.Collections.Generic;

namespace Everest.Core;

public sealed record TraceEvent(DateTime AtUtc, string? Node, string What, double Ms, IReadOnlyList<TraceItem> Items);
