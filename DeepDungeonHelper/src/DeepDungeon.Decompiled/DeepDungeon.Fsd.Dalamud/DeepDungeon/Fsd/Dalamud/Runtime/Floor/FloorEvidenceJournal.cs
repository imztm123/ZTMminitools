using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class FloorEvidenceJournal : IDisposable
{
	private const string JournalDirectoryName = "DeepDungeonResearch";

	private readonly Channel<FloorEvidenceBundle> _pending = Channel.CreateUnbounded<FloorEvidenceBundle>(new UnboundedChannelOptions
	{
		SingleReader = true,
		SingleWriter = true,
		AllowSynchronousContinuations = false
	});

	private readonly Task _writerTask;

	private readonly IFloorEvidenceObserver? _observer;

	private bool _disposed;

	public string FilePath { get; }

	public FloorEvidenceJournal(IFloorEvidenceObserver? observer = null)
		: this(Service.PluginInterface.GetPluginConfigDirectory(), observer)
	{
	}

	internal FloorEvidenceJournal(string configDirectory, IFloorEvidenceObserver? observer = null)
	{
		FloorEvidenceJournal floorEvidenceJournal = this;
		_observer = observer;
		string journalDirectory = Path.Combine(configDirectory, "DeepDungeonResearch");
		string journalPath = Path.Combine(journalDirectory, $"floor-evidence-v3-{DateTime.UtcNow:yyyyMMdd-HHmmssfffffff}-{Guid.NewGuid():N}.jsonl");
		_writerTask = Task.Run(() => floorEvidenceJournal.WriteLoopAsync(journalDirectory, journalPath));
		FilePath = journalPath;
	}

	public void Enqueue(FloorEvidenceBundle bundle)
	{
		if (_disposed)
		{
			Service.Log.Error("[FloorEvidenceJournal] Rejected finalized floor " + bundle.FloorInstanceId + ": journal is disposed.");
		}
		else if (!_pending.Writer.TryWrite(bundle))
		{
			Service.Log.Error("[FloorEvidenceJournal] Failed to queue finalized floor " + bundle.FloorInstanceId + ".");
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_pending.Writer.TryComplete();
		try
		{
			_writerTask.GetAwaiter().GetResult();
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FloorEvidenceJournal] Writer shutdown failed: {value}");
		}
	}

	private async Task WriteLoopAsync(string journalDirectory, string journalPath)
	{
		try
		{
			Directory.CreateDirectory(journalDirectory);
			JsonSerializerOptions options = new JsonSerializerOptions
			{
				PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
				DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
				Converters = { (JsonConverter)new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
			};
			await using FileStream stream = new FileStream(journalPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 16384, FileOptions.Asynchronous);
			await using StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			DeepDungeonRunRecorder.RetainApplicableRunLogFiles(journalDirectory, journalPath, "floor-evidence-v*.jsonl");
			await foreach (FloorEvidenceBundle bundle in _pending.Reader.ReadAllAsync())
			{
				try
				{
					string value = JsonSerializer.Serialize(bundle, options);
					await writer.WriteLineAsync(value);
					await writer.FlushAsync();
					NotifyObserver(bundle);
				}
				catch (Exception value2)
				{
					Service.Log.Error($"[FloorEvidenceJournal] Failed to append floor {bundle.FloorInstanceId}: {value2}");
				}
			}
		}
		catch (Exception ex)
		{
			Service.Log.Error($"[FloorEvidenceJournal] Writer failed for {journalPath}: {ex}");
			_pending.Writer.TryComplete(ex);
		}
	}

	private void NotifyObserver(FloorEvidenceBundle bundle)
	{
		if (_observer == null)
		{
			return;
		}
		try
		{
			_observer.OnFloorEvidencePersisted(bundle);
		}
		catch (Exception value)
		{
			Service.Log.Error($"[FloorEvidenceJournal] Host observer rejected floor {bundle.FloorInstanceId}: {value}");
		}
	}
}
