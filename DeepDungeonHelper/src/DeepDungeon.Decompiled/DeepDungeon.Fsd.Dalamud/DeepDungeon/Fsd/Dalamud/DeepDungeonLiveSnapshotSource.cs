using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal interface IDeepDungeonLiveSnapshotSource
{
	bool TryReadLive(out DeepDungeonStateSnapshot snapshot, out uint territoryId, out string reason);
}

internal sealed class NativeDeepDungeonLiveSnapshotSource : IDeepDungeonLiveSnapshotSource
{
	public bool TryReadLive(out DeepDungeonStateSnapshot snapshot, out uint territoryId, out string reason)
	{
		territoryId = 0u;
		try
		{
			territoryId = Service.ClientState.TerritoryType;
			return DeepDungeonScope.TryReadLive(out snapshot, out reason, forScopeGate: true);
		}
		catch (System.Exception ex)
		{
			snapshot = default(DeepDungeonStateSnapshot);
			reason = "scope-read-failed:" + ex.GetType().Name;
			return false;
		}
	}
}
