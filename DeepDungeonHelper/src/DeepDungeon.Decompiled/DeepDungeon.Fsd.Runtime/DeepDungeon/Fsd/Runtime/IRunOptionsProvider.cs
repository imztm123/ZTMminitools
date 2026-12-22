using System;

namespace DeepDungeon.Fsd.Runtime;

public interface IRunOptionsProvider
{
	RunOptions Current { get; }

	long Version { get; }

	void Set(RunOptions options);

	void Update(Action<RunOptions> update);
}
