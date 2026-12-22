using System;

namespace Everest.Core;

public sealed record TraceNow(string? Node, string Lib, string Op, DateTime StartedUtc);
