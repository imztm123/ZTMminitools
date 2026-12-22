namespace NewFolder3;

internal sealed record NewFolder3AccessDecision(bool IsAllowed, string Reason)
{
	internal static NewFolder3AccessDecision Allowed()
	{
		return new NewFolder3AccessDecision(IsAllowed: true, "Public build profile allows all access.");
	}

	internal static NewFolder3AccessDecision Denied(string reason)
	{
		return new NewFolder3AccessDecision(IsAllowed: false, reason);
	}
}
