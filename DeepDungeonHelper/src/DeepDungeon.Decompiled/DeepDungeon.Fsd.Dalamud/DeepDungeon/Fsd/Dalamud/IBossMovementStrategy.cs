using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud;

public interface IBossMovementStrategy
{
	string Name { get; }

	bool SuppressCombatItems { get; }

	bool RequestsNorthCamera { get; }

	void Start();

	unsafe string? Update(InstanceContentDeepDungeon* dungeon);

	void Stop();
}
