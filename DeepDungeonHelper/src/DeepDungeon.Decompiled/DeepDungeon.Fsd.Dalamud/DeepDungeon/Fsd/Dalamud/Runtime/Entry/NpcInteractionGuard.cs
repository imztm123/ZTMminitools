#nullable enable
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Client.Game;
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
        => Dispatch(baseId, statusPrefix, out status, out interacted, expected, false, out _);

    // The entrance caller has already prepared the target on a previous tick.
    // Never silently select a replacement in the same frame as the click.
    internal static bool TryEnter(uint baseId, ulong expected, out string status, out ulong? result)
        => Dispatch(baseId, "DDH entry", out status, out _, expected, true, out result);

    private static unsafe bool Dispatch(uint baseId, string statusPrefix, out string status, out ulong interacted,
        ulong expected, bool mustBeSelected, out ulong? result)
    {
        result = null;
        interacted = 0;
		status = statusPrefix + ": locating NPC";
		IGameObject? gameObject = FindByBaseId(baseId);
		if (gameObject == null || (expected != 0 && gameObject.GameObjectId != expected))
		{
			status = statusPrefix + ": NPC not found, waiting for load...";
			return false;
		}
		IPlayerCharacter? localPlayer = Service.LocalPlayer;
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
        if (!mustBeSelected && (ptr->Target != actual || NeedsRetarget(Service.TargetManager.Target?.GameObjectId, id)))
            Service.TargetManager.Target = gameObject;
        if (ptr->Target != actual || Service.TargetManager.Target?.GameObjectId != id) return false;
        if (mustBeSelected && !EntranceNpcRetry.Facing(EntranceNpcRetry.Angle(
            localPlayer.Position,gameObject.Position,localPlayer.Rotation))) return false;
        result = ptr->InteractWithObject(actual, checkLineOfSight: true);
        interacted = id;
		status = statusPrefix + ": interacted with NPC";
		return true;
	}

    internal static unsafe bool Selected(IGameObject npc)
    {
        var system = TargetSystem.Instance();
        return system != null && npc.Address != 0 && system->Target == (GameObject*)npc.Address &&
            !NeedsRetarget(Service.TargetManager.Target?.GameObjectId, npc.GameObjectId);
    }

    internal static unsafe bool PrepareEntrance(IGameObject npc, bool turn)
    {
        if (npc.Address == 0 || npc.GameObjectId == 0 || !npc.IsTargetable || npc.IsDead) return false;
        var aim = npc.Position;
        if (!Selected(npc)) Service.TargetManager.Target = npc;
        if (!turn || !float.IsFinite(aim.LengthSquared()) ||
            Service.LocalPlayer is not { IsDead:false,IsCasting:false,Address:not 0 } player ||
            DutyState.IsClientTransitioning || UserMovementInput.IsActive ||
            CameraInputCompat.GetCameraInputSource()!=0 || EntranceTravel.BlockReason()!=null ||
            !Selected(npc)) return false;
        var delta=aim-player.Position;
        if (!float.IsFinite(delta.LengthSquared()) || delta.X*delta.X+delta.Z*delta.Z<.01f) return false;
        var manager = ActionManager.Instance();
        if (manager == null) return false;
        manager->AutoFaceTargetPosition(&aim, 0xE0000000uL);
        // Auto-face may be disabled or ignored. Use the same game rotation
        // primitive as gaze handling. Callers re-read on a later framework tick.
        if (!EntranceNpcRetry.Facing(EntranceNpcRetry.Angle(player.Position,aim,player.Rotation)) && Selected(npc))
            ((GameObject*)player.Address)->SetRotation(System.MathF.Atan2(delta.X,delta.Z));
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
