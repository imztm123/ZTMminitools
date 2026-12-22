namespace NewFolder3;

internal interface INewFolder3AccessGate
{
	NewFolder3AccessDecision Current { get; }

	string FsdStartDenialNotice { get; }

	bool TryAuthorizeFsdStart(out string error);
}
