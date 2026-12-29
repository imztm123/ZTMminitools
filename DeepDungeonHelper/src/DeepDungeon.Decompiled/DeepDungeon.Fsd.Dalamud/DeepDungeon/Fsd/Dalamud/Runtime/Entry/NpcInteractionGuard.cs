using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal static class NpcInteractionGuard
{
	public static readonly NavigationRange InteractionRange = new NavigationRange(5.5f, NavigationDistanceMetric.Spatial);

	public static float MaxInteractDistance => InteractionRange.Radius;

	public unsafe static bool TryInteract(uint baseId, string statusPrefix, out string status)
        => TryInteract(baseId, statusPrefix, out status, out _);

    internal unsafe static bool TryInteract(uint baseId, string statusPrefix, out string status, out ulong interacted, ulong expected = 0)
    {
        interacted = 0;
		status = statusPrefix + ": locating NPC";
		IGameObject gameObject = FindByBaseId(baseId);
		if (gameObject == null || (expected != 0 && gameObject.GameObjectId != expected))
		{
			status = statusPrefix + ": NPC not found, waiting for load...";
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			status = statusPrefix + ": waiting for player";
			return false;
		}
		float value = InteractionRange.Distance(localPlayer.Position, gameObject.Position);
		if (!InteractionRange.Contains(localPlayer.Position, gameObject.Position))
		{
			status = $"{statusPrefix}: NPC too far ({value:F1}m); move near entry NPC";
			return false;
		}
		TargetSystem* ptr = TargetSystem.Instance();
		if (ptr == null)
		{
			status = statusPrefix + ": target system unavailable";
			return false;
		}
        var actual = (GameObject*)gameObject.Address;
        if (actual == null || actual->BaseId != baseId) return false;
        ulong id = gameObject.GameObjectId;
        if (ptr->Target != actual || NeedsRetarget(Service.TargetManager.Target?.GameObjectId, id))
            Service.TargetManager.Target = gameObject;
        if (ptr->Target != actual || Service.TargetManager.Target?.GameObjectId != id) return false;
        ptr->InteractWithObject(actual);
        interacted = id;
		status = statusPrefix + ": interacted with NPC";
		return true;
	}

    internal static bool NeedsRetarget(ulong? selected, ulong actual) => selected != actual;

    internal static bool BetterCandidate(uint expected, uint found, bool live, bool targetable, float distance, float nearest)
        => expected == found && live && targetable && distance >= 0 && distance < nearest;

    internal static IGameObject? FindByBaseId(uint baseId)
    {
        if (Service.LocalPlayer is not { } player) return null;
        var pos = player.Position;
        var best = default(IGameObject);
        float nearest = float.PositiveInfinity;
        foreach (var obj in Service.GameObjects)
        {
            if (obj == null || obj.BaseId != baseId || obj.Address == 0 || obj.GameObjectId == 0) continue;
            float distance = InteractionRange.Distance(pos, obj.Position);
            if (!BetterCandidate(baseId, obj.BaseId, !obj.IsDead, obj.IsTargetable, distance, nearest)) continue;
            nearest = distance;
            best = obj;
        }
        return best;
    }
}
