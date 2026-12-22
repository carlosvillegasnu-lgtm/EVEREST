using System;

namespace Everest.Core;

public sealed class PendingException : Exception
{
	public PendingException(string message)
		: base(message)
	{
	}
}
