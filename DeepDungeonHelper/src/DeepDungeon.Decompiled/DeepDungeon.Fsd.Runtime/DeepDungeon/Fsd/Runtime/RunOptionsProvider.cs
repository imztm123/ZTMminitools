using System;
using System.Threading;

namespace DeepDungeon.Fsd.Runtime;

public sealed class RunOptionsProvider : IRunOptionsProvider
{
	private sealed record PublishedRunOptions(RunOptions Options, long Version);

	private readonly object _lock = new object();

	private PublishedRunOptions _published;

	public RunOptions Current => Volatile.Read(in _published).Options;

	public long Version => Volatile.Read(in _published).Version;

	public RunOptionsProvider(RunOptions defaults)
	{
		_published = new PublishedRunOptions(defaults?.Copy() ?? new RunOptions(), 0L);
	}

	public void Set(RunOptions options)
	{
		if (options == null)
		{
			return;
		}
		lock (_lock)
		{
			PublishedRunOptions publishedRunOptions = Volatile.Read(in _published);
			Volatile.Write(ref _published, new PublishedRunOptions(options.Copy(), publishedRunOptions.Version + 1));
		}
	}

	public void Update(Action<RunOptions> update)
	{
		if (update == null)
		{
			return;
		}
		lock (_lock)
		{
			PublishedRunOptions publishedRunOptions = Volatile.Read(in _published);
			RunOptions runOptions = publishedRunOptions.Options.Copy();
			update(runOptions);
			Volatile.Write(ref _published, new PublishedRunOptions(runOptions, publishedRunOptions.Version + 1));
		}
	}
}
