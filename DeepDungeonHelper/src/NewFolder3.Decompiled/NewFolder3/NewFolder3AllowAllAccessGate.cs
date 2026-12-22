namespace NewFolder3;

internal sealed class NewFolder3AllowAllAccessGate : INewFolder3AccessGate
{
	public NewFolder3AccessDecision Current => NewFolder3AccessDecision.Allowed();

	public string FsdStartDenialNotice => string.Empty;

	public bool TryAuthorizeFsdStart(out string error)
	{
		error = string.Empty;
		return true;
	}
}
