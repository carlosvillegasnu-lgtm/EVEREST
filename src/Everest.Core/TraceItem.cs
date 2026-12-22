namespace Everest.Core;

public sealed record TraceItem(string Lib, string Op, double Ms, int Calls, bool Parallel);
