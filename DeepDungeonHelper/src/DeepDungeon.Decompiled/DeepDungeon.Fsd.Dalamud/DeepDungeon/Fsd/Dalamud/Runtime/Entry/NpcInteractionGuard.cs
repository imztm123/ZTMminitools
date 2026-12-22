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
	{
		status = statusPrefix + ": locating NPC";
		IGameObject gameObject = FindByBaseId(baseId);
		if (gameObject == null)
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
		if (ptr->Target == null || ptr->Target->BaseId != baseId)
		{
			ptr->Target = (GameObject*)gameObject.Address;
		}
		ptr->InteractWithObject((GameObject*)gameObject.Address);
		status = statusPrefix + ": interacted with NPC";
		return true;
	}

	internal static IGameObject? FindByBaseId(uint baseId)
	{
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject != null && gameObject.BaseId == baseId)
			{
				return gameObject;
			}
		}
		return null;
	}
}
