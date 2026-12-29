using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class DeepDungeonSceneObservation
{
	internal unsafe static object? CaptureCurrent()
	{
		EventFramework* ptr = EventFramework.Instance();
		if (ptr != null)
		{
			return Capture(ptr->GetInstanceContentDeepDungeon());
		}
		return null;
	}

	internal unsafe static object? Capture(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return null;
		}
		object[] array = new object[16];
		for (int i = 0; i < array.Length; i++)
		{
			ref InstanceContentDeepDungeon.DeepDungeonItemInfo reference = ref dd->Items[i];
			array[i] = new
			{
				slot = i,
				itemId = reference.ItemId,
				count = reference.Count,
				flags = reference.Flags,
				usable = reference.IsUsable,
				active = reference.IsActive
			};
		}
		List<object> list = new List<object>();
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && PassageLocator.IsPassageBase(gameObject.BaseId))
			{
				GameObject* address = (GameObject*)gameObject.Address;
				EventObject* address2 = (EventObject*)gameObject.Address;
				SharedGroupLayoutInstance* sharedGroupLayoutInstance = address->SharedGroupLayoutInstance;
				ILayoutInstance* ptr = (ILayoutInstance*)sharedGroupLayoutInstance;
				list.Add(new
				{
					actorId = gameObject.GameObjectId,
					baseId = gameObject.BaseId,
					position = new
					{
						x = gameObject.Position.X,
						y = gameObject.Position.Y,
						z = gameObject.Position.Z
					},
					targetable = gameObject.IsTargetable,
					eventState = address->EventState,
					passageEligible = PassageLocator.IsAvailablePassage(gameObject),
					visibility = ObjectLayoutCompat.Visibility(address),
					renderFlags = (ulong)address->RenderFlags,
					targetableFlags = (byte)address->TargetableStatus,
					sharedTimelineState = ObjectLayoutCompat.SharedTimelineState(address2),
					arg = ObjectLayoutCompat.Arg(address2),
					eventFlags = ObjectLayoutCompat.Flags(address2),
					drawObjectPresent = (address->DrawObject != null),
					drawVisible = ((address->DrawObject != null) ? new bool?(address->DrawObject->IsVisible) : ((bool?)null)),
					sharedGroup = ((sharedGroupLayoutInstance == null) ? null : new
					{
						active = LayoutCompat.IsActive(ptr),
						flags1 = ptr->Flags1,
						flags2 = ptr->Flags2,
						flags3 = ptr->Flags3,
						prefabFlags1 = sharedGroupLayoutInstance->PrefabFlags1,
						prefabFlags2 = sharedGroupLayoutInstance->PrefabFlags2,
						playingTimelineIndex = LayoutCompat.PlayingTimelineIndex(sharedGroupLayoutInstance)
					})
				});
			}
		}
		return new
		{
			capturedAtUtc = DateTime.UtcNow,
			dungeonId = dd->DeepDungeonId,
			floor = dd->Floor,
			passageProgress = dd->PassageProgress,
			activeLayoutIndex = dd->ActiveLayoutIndex,
			layoutInitializationType = dd->LayoutInitializationType,
			items = array,
			passages = list
		};
	}
}
