using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class PassageLocator
{
	private static readonly uint[] PassageBaseIds = new uint[4] { 2007188u, 2009507u, 2013287u, 2014756u };

	internal unsafe static bool TryResolveRequestedRoom(InstanceContentDeepDungeon* dd, int room, out Vector3 destination, out bool usedActor)
	{
		destination = default;
		usedActor = false;
		if (dd == null || (uint)room >= 25u || !MapPos.TryGetRoomCenter(dd, room, out var center))
		{
			return false;
		}
		List<PassageSearchPoint> list = new List<PassageSearchPoint>();
		Span<InstanceContentDeepDungeon.RoomFlags> mapData = dd->MapData;
		for (int i = 0; i < mapData.Length; i++)
		{
			if (mapData[i] != InstanceContentDeepDungeon.RoomFlags.None && MapPos.TryGetRoomCenter(dd, i, out var center2))
			{
				list.Add(new PassageSearchPoint(i, center2));
			}
		}
		List<PassageBeacon> list2 = new List<PassageBeacon>();
		foreach (IGameObject actor in Service.GameObjects)
		{
			if (actor.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && IsPassageBase(actor.BaseId) && actor.Address != IntPtr.Zero)
			{
				int room2 = ((list.Count > 0) ? list.MinBy((PassageSearchPoint point) => Vector3.DistanceSquared(point.Position, actor.Position)).Room : (-1));
				list2.Add(new PassageBeacon(actor.GameObjectId, actor.BaseId, ObjectLayoutCompat.SharedTimelineState((EventObject*)actor.Address), room2, actor.Position));
			}
		}
		Vector3 from = Service.LocalPlayer?.Position ?? center;
		PassageGoal? passageGoal = PassageGoalPolicy.Select(list2, new _003C_003Ez__ReadOnlySingleElementList<PassageSearchPoint>(new PassageSearchPoint(room, center)), (Vector3 position) => Vector3.DistanceSquared(from, position), (PassageGoal _) => true, 0uL, room);
		if (passageGoal.HasValue)
		{
			PassageGoal valueOrDefault = passageGoal.GetValueOrDefault();
			destination = valueOrDefault.Position;
			usedActor = !valueOrDefault.IsSearch;
			return true;
		}
		return false;
	}

	internal static bool TryGetPassageActorPosition(FloorObjectEvidenceSnapshot evidence, out Vector3 dest)
	{
		dest = default;
		if (!evidence.Available)
		{
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		float num = float.MaxValue;
		bool flag = false;
		for (int i = 0; i < evidence.PassageActors.Count; i++)
		{
			FloorObjectEvidence floorObjectEvidence = evidence.PassageActors[i];
			if (NativePassageAvailability.IsAvailable(floorObjectEvidence.BaseId, floorObjectEvidence.SharedTimelineState))
			{
				float num2 = ((localPlayer == null) ? 0f : Vector3.DistanceSquared(localPlayer.Position, floorObjectEvidence.Position));
				if (!flag || !(num2 >= num))
				{
					dest = floorObjectEvidence.Position;
					num = num2;
					flag = true;
				}
			}
		}
		return flag;
	}

	internal static bool IsPassageBase(uint baseId)
	{
		for (int i = 0; i < PassageBaseIds.Length; i++)
		{
			if (baseId == PassageBaseIds[i])
			{
				return true;
			}
		}
		return false;
	}

	internal unsafe static bool IsAvailablePassage(IGameObject obj)
	{
		if (!IsPassageBase(obj.BaseId))
		{
			return false;
		}
		if (obj.BaseId == 2009507)
		{
			if (obj.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && obj.Address != IntPtr.Zero)
			{
				return NativePassageAvailability.IsAvailable(obj.BaseId, ObjectLayoutCompat.SharedTimelineState((EventObject*)obj.Address));
			}
			return false;
		}
		return true;
	}
}
