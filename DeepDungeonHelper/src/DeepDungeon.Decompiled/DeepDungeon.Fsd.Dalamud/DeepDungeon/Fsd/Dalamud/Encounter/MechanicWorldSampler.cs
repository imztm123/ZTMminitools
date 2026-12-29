using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Party;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud.Coord;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Common.Math;
using Lumina.Excel.Sheets;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal static class MechanicWorldSampler
{
	private const byte SpellActionType = 1;

	private static ushort _cachedTerritory;

	private static ushort _cachedCfc;

	private static readonly Dictionary<uint, bool> GroundTargetedActions = new Dictionary<uint, bool>();

	internal static ulong Id(IGameObject? obj)
	{
		if (obj == null)
		{
			return 0uL;
		}
		uint entityId = obj.EntityId;
		ulong num = ((entityId != 0 && entityId != 3758096384u) ? obj.EntityId : obj.GameObjectId);
		if (num != 0L && num != 3758096384u && num >> 56 != 255)
		{
			return num;
		}
		return 0uL;
	}

	public unsafe static MechanicWorldFrame Capture(MechanicCastLocationCache? castLocations, DateTime now, DisplacementTimingTracker? displacements = null)
	{
		ushort territory = (ushort)Service.ClientState.TerritoryType;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		List<MechanicActorIncomingEffects> list = new List<MechanicActorIncomingEffects>();
		MechanicActorSnapshot[] array = CaptureActors(list, castLocations, now);
		List<MechanicTimelineObservation> list2 = new List<MechanicTimelineObservation>();
		if (displacements != null && displacements.HasPendingReceipts)
		{
			MechanicActorSnapshot[] array2 = array;
			foreach (MechanicActorSnapshot mechanicActorSnapshot in array2)
			{
				if (!displacements.TryGetTimelineAction(mechanicActorSnapshot.EntityId, out var action, out var sequence))
				{
					continue;
				}
				IGameObject gameObject = Service.GameObjects.SearchByEntityId((uint)mechanicActorSnapshot.EntityId);
				if (gameObject != null)
				{
					MechanicTimelineObservation? mechanicTimelineObservation = MechanicTimelineReader.Capture((Character*)gameObject.Address, mechanicActorSnapshot.EntityId, action, sequence, now);
					if (mechanicTimelineObservation.HasValue)
					{
						MechanicTimelineObservation valueOrDefault = mechanicTimelineObservation.GetValueOrDefault();
						list2.Add(valueOrDefault);
					}
				}
			}
		}
		(byte, System.Numerics.Vector3?)[] waymarks = new (byte, System.Numerics.Vector3?)[8];
		return new MechanicWorldFrame(territory, ResolveCfc(territory), Id(localPlayer), Id(Service.TargetManager.Target), CaptureParty(localPlayer), waymarks, array)
		{
			IncomingEffects = list.ToArray(),
			ActionTimelines = list2.ToArray(),
			Displacement = ((localPlayer == null) ? ((NativeDisplacementObservation?)null) : NativeDisplacementReader.Capture((Character*)localPlayer.Address, now))
		};
	}

	private unsafe static MechanicActorSnapshot[] CaptureActors(List<MechanicActorIncomingEffects> incoming, MechanicCastLocationCache? castLocations, DateTime now)
	{
		IObjectTable gameObjects = Service.GameObjects;
		List<MechanicActorSnapshot> list = new List<MechanicActorSnapshot>(gameObjects.Length);
		for (int i = 0; i < gameObjects.Length; i++)
		{
			IGameObject gameObject;
			try
			{
				gameObject = gameObjects[i];
			}
			catch
			{
				continue;
			}
			if (gameObject == null || gameObject.Address == IntPtr.Zero)
			{
				continue;
			}
			ulong num = Id(gameObject);
			if (num == 0L)
			{
				continue;
			}
			GameObject* address = (GameObject*)gameObject.Address;
			Character* ptr = (Character*)(address->IsCharacter() ? address : null);
			IBattleChara battleChara = gameObject as IBattleChara;
			BattleChara* ptr2 = ((battleChara != null) ? ((BattleChara*)gameObject.Address) : ((BattleChara*)null));
			bool isAlly = ptr == null || ActionManager.ClassifyTarget(ptr) != ActionManager.TargetCategory.Enemy;
			MechanicCastSnapshot cast = null;
			MechanicStatusDto[] statuses = Array.Empty<MechanicStatusDto>();
			uint curHp = 0u;
			uint maxHp = 0u;
			uint curMp = 0u;
			uint maxMp = 0u;
			byte shieldPercent = 0;
			byte modelState = 0;
			byte animState = 0;
			byte animState2 = 0;
			uint nameID = 0u;
			uint classJobId = 0u;
			int level = 0;
			bool inCombat = false;
			uint tetherId = 0u;
			ulong tetherTargetId = 0uL;
			if (battleChara != null && ptr2 != null)
			{
				curHp = battleChara.CurrentHp;
				maxHp = battleChara.MaxHp;
				curMp = battleChara.CurrentMp;
				maxMp = battleChara.MaxMp;
				shieldPercent = battleChara.ShieldPercentage;
				nameID = battleChara.NameId;
				classJobId = battleChara.ClassJob.RowId;
				level = battleChara.Level;
				inCombat = ptr2->InCombat;
				modelState = ptr2->Timeline.ModelState;
				animState = ptr2->Timeline.AnimationState[0];
				animState2 = ptr2->Timeline.AnimationState[1];
				ref VfxContainer.Tether reference = ref ptr2->Vfx.Tethers[0];
				if (reference.Id != 0)
				{
					tetherId = reference.Id;
					tetherTargetId = reference.TargetId;
				}
				CastInfo* castInfo = ptr2->GetCastInfo();
				if (castInfo != null && castInfo->IsCasting && castInfo->ActionId != 0 && float.IsFinite(castInfo->CurrentCastTime) && float.IsFinite(castInfo->TotalCastTime))
				{
					float rotation = (float.IsFinite(ptr2->CastRotation) ? ptr2->CastRotation : 0f);
					FFXIVClientStructs.FFXIV.Common.Math.Vector3 vector = castInfo->TargetLocation;
					float num2 = Math.Clamp(castInfo->CurrentCastTime, 0f, Math.Max(0f, castInfo->TotalCastTime));
					if (castLocations != null && castLocations.TryGet(gameObject.EntityId, castInfo->ActionId, (byte)castInfo->ActionType, now, num2, out var position, out var rotation2))
					{
						vector = position;
						rotation = rotation2;
					}
					else
					{
						if ((byte)castInfo->ActionType != 1 || !IsGroundTargeted(castInfo->ActionId))
						{
							vector = Service.GameObjects.SearchById(castInfo->TargetId)?.Position ?? gameObject.Position;
						}
						castLocations?.RememberFallback(gameObject.EntityId, castInfo->ActionId, (byte)castInfo->ActionType, now, num2, castInfo->TotalCastTime, vector, rotation);
					}
					cast = new MechanicCastSnapshot(castInfo->ActionId, (byte)castInfo->ActionType == 1, castInfo->TargetId, rotation, vector, castInfo->TotalCastTime, castInfo->Interruptible)
					{
						ElapsedTime = num2
					};
				}
				else
				{
					castLocations?.Forget(gameObject.EntityId);
				}
				StatusManager* statusManager = ptr2->GetStatusManager();
				int num3 = ((statusManager != null) ? statusManager->NumValidStatuses : 0);
				if (num3 > 0)
				{
					List<MechanicStatusDto> list2 = new List<MechanicStatusDto>(num3);
					for (int j = 0; j < statusManager->Status.Length; j++)
					{
						ref FFXIVClientStructs.FFXIV.Client.Game.Status reference2 = ref statusManager->Status[j];
						if (reference2.StatusId != 0)
						{
							list2.Add(new MechanicStatusDto(j, reference2.StatusId, reference2.Param, (uint)reference2.SourceObject.Id, reference2.RemainingTime));
						}
					}
					statuses = list2.ToArray();
				}
			}
			list.Add(new MechanicActorSnapshot(num, gameObject.BaseId, i, address->LayoutId, gameObject.Name.TextValue, nameID, (byte)gameObject.ObjectKind, gameObject.SubKind, classJobId, level, gameObject.Position, gameObject.Rotation, gameObject.HitboxRadius, curHp, maxHp, shieldPercent, curMp, maxMp, gameObject.IsTargetable, isAlly, gameObject.IsDead, inCombat, gameObject.OwnerId, gameObject.TargetObjectId, address->FateId, (int)address->RenderFlags, address->EventState, modelState, animState, animState2, tetherId, tetherTargetId, cast, statuses));
			if (ptr == null)
			{
				continue;
			}
			ActionEffectHandler* actionEffectHandler = ptr->GetActionEffectHandler();
			if (actionEffectHandler == null)
			{
				continue;
			}
			List<MechanicIncomingEffectSlot> list3 = null;
			for (int k = 0; k < 32; k++)
			{
				ref ActionEffectHandler.EffectEntry reference3 = ref actionEffectHandler->IncomingEffects[k];
				if (reference3.GlobalSequence != 0)
				{
					ulong[] array = new ulong[8];
					ActionEffectHandler.TargetEffects effects = reference3.Effects;
					ulong* ptr3 = (ulong*)(&effects);
					for (int l = 0; l < 8; l++)
					{
						array[l] = ptr3[l];
					}
					(list3 ?? (list3 = new List<MechanicIncomingEffectSlot>(2))).Add(new MechanicIncomingEffectSlot(k, reference3.GlobalSequence, reference3.TargetIndex, (byte)reference3.ActionType, reference3.ActionId, reference3.Source, reference3.TargetConfirmed, array));
				}
			}
			if (list3 != null)
			{
				incoming.Add(new MechanicActorIncomingEffects(num, list3.ToArray()));
			}
		}
		return list.ToArray();
	}

	private static bool IsGroundTargeted(uint actionId)
	{
		if (GroundTargetedActions.TryGetValue(actionId, out var value))
		{
			return value;
		}
		value = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()?.GetRowOrDefault(actionId)?.TargetArea == true;
		if (GroundTargetedActions.Count >= 2048)
		{
			GroundTargetedActions.Clear();
		}
		GroundTargetedActions[actionId] = value;
		return value;
	}

	private unsafe static MechanicPartySlotDto[] CaptureParty(IGameObject? localPlayer)
	{
		ulong num = Id(localPlayer);
		if (num == 0L)
		{
			return Array.Empty<MechanicPartySlotDto>();
		}
		List<MechanicPartySlotDto> list = new List<MechanicPartySlotDto>(8)
		{
			new MechanicPartySlotDto(0, 0uL, num, localPlayer.Name.TextValue)
		};
		IPartyList partyList = Service.PartyList;
		uint entityId;
		for (int i = 0; i < partyList.Length; i++)
		{
			if (list.Count >= 8)
			{
				break;
			}
			IPartyMember partyMember = partyList[i];
			if (partyMember == null)
			{
				continue;
			}
			entityId = partyMember.EntityId;
			if (entityId != 0 && entityId != 3758096384u)
			{
				if (partyMember.EntityId == num)
				{
					list[0] = new MechanicPartySlotDto(0, (ulong)partyMember.ContentId, num, partyMember.Name.TextValue);
				}
				else
				{
					list.Add(new MechanicPartySlotDto(list.Count, (ulong)partyMember.ContentId, partyMember.EntityId, partyMember.Name.TextValue));
				}
			}
		}
		entityId = Service.ClientState.TerritoryType;
		if (entityId == 995 || entityId == 1038)
		{
			UIState* ptr = UIState.Instance();
			if (ptr != null && ptr->Buddy.DutyHelperInfo.HasHelpers && ptr->Buddy.DutyHelperInfo.DutyHelpers != null)
			{
				for (int j = 0; j < 7; j++)
				{
					if (list.Count >= 8)
					{
						break;
					}
					uint entityId2 = ptr->Buddy.DutyHelperInfo.DutyHelpers[j].EntityId;
					if (entityId2 == 0 || entityId2 == 3758096384u)
					{
						continue;
					}
					bool flag = false;
					foreach (MechanicPartySlotDto item in list)
					{
						flag |= item.InstanceId == entityId2;
					}
					if (!flag)
					{
						IGameObject gameObject = Service.GameObjects.SearchById(entityId2);
						if (gameObject != null)
						{
							list.Add(new MechanicPartySlotDto(list.Count, 0uL, entityId2, gameObject.Name.TextValue));
						}
					}
				}
			}
		}
		return list.ToArray();
	}

	internal static ushort ResolveCfc(ushort territory)
	{
		if (_cachedTerritory == territory)
		{
			return _cachedCfc;
		}
		ushort num = 0;
		try
		{
			ContentFinderCondition? contentFinderCondition = (Service.DataManager.GetExcelSheet<TerritoryType>()?.GetRowOrDefault(territory))?.ContentFinderCondition.ValueNullable;
			if (contentFinderCondition.HasValue)
			{
				num = (ushort)contentFinderCondition.GetValueOrDefault().RowId;
			}
		}
		catch
		{
		}
		_cachedTerritory = territory;
		_cachedCfc = num;
		return num;
	}
}
