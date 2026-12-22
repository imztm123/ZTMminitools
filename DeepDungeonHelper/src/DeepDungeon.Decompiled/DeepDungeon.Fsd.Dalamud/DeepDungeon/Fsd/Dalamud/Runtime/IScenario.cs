using System;
using Dalamud.Plugin.Services;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public interface IScenario : IDisposable
{
	string Name { get; }

	bool IsComplete { get; }

	bool ShouldLoop { get; }

	bool RequiresDutyCompletionEvent { get; }

	bool CountsAsCycle => true;

	bool RecoversDutyFailure => false;

	void Initialize(RunContext context);

	void Update(IFramework framework);
}
