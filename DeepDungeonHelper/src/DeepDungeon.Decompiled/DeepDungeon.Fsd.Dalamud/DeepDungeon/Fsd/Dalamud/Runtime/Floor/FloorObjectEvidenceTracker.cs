using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class FloorObjectEvidenceTracker : IDisposable
{
	private const long RefreshIntervalMs = 100L;

	private long _lastRefreshAtMs;

	private long _invalidationVersion;

	private long _consumedInvalidationVersion;

	private long _lastErrorAtMs;

	public FloorObjectEvidenceSnapshot? Current { get; private set; }

	public long RefreshCount { get; private set; }

	public long FullScanCount { get; private set; }

	public long InvalidationCount => _invalidationVersion;

	public bool IsDisposed { get; private set; }

	public void Invalidate()
	{
		if (!IsDisposed)
		{
			_invalidationVersion++;
		}
	}

	public unsafe FloorObjectEvidenceRefreshResult RefreshIfDue(uint dungeonId)
	{
		if (IsDisposed)
		{
			return default;
		}
		long tickCount = Environment.TickCount64;
		FloorObjectEvidenceRefreshDecision floorObjectEvidenceRefreshDecision = FloorObjectEvidenceRefreshPlanner.Decide(new FloorObjectEvidenceRefreshSnapshot(tickCount, _lastRefreshAtMs, _invalidationVersion, _consumedInvalidationVersion, Current != null, 100L));
		if (!floorObjectEvidenceRefreshDecision.ShouldRefresh)
		{
			return default;
		}
		_lastRefreshAtMs = tickCount;
		_consumedInvalidationVersion = _invalidationVersion;
		RefreshCount++;
		int num = 0;
		Vector3? playerPosition = Service.LocalPlayer?.Position;
		try
		{
			List<FloorChestEvidence> list = new List<FloorChestEvidence>();
			List<FloorHoardIndicatorEvidence> list2 = new List<FloorHoardIndicatorEvidence>();
			List<FloorObjectEvidence> list3 = new List<FloorObjectEvidence>();
			List<FloorObjectEvidence> list4 = new List<FloorObjectEvidence>();
			foreach (IGameObject gameObject in Service.GameObjects)
			{
				if (gameObject != null)
				{
					num++;
					FloorObjectEvidence floorObjectEvidence = new FloorObjectEvidence(gameObject.ObjectIndex, gameObject.GameObjectId, gameObject.EntityId, gameObject.BaseId, gameObject.Position, gameObject.IsTargetable, gameObject.ObjectKind.ToString(), (byte)Math.Clamp(playerPosition.HasValue ? Vector3.Distance(playerPosition.Value, gameObject.Position) : 0f, 0f, 255f), (ushort)((gameObject.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && PassageLocator.IsPassageBase(gameObject.BaseId)) ? ObjectLayoutCompat.SharedTimelineState((EventObject*)gameObject.Address) : 0));
					if (FsdChestInteraction.TryClassify(gameObject, out var kind))
					{
						bool flag = gameObject.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Treasure;
						bool flag2 = gameObject.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj;
						Treasure* ptr = (flag ? ((Treasure*)gameObject.Address) : ((Treasure*)null));
						NativeTreasureCompletionKind nativeTreasureCompletionKind = (flag ? NativeTreasureCompletionKind.TreasureState : (flag2 ? NativeTreasureCompletionKind.EventObjectTargetable : NativeTreasureCompletionKind.Unavailable));
						list.Add(new FloorChestEvidence(floorObjectEvidence, kind, nativeTreasureCompletionKind != NativeTreasureCompletionKind.Unavailable, nativeTreasureCompletionKind, (ptr != null) ? ptr->State : Treasure.TreasureState.Unopened, (ptr != null) ? ptr->Flags : Treasure.TreasureFlags.None));
					}
					if (gameObject.BaseId == 2007542)
					{
						list2.Add(new FloorHoardIndicatorEvidence(floorObjectEvidence, gameObject.Name.ToString(), gameObject.ObjectKind.ToString(), gameObject.SubKind, $"0x{((IntPtr)gameObject.Address).ToInt64():X}"));
					}
					if (IsSightTrapIndicatorBaseId(dungeonId, gameObject.BaseId))
					{
						list3.Add(floorObjectEvidence);
					}
					if (PassageLocator.IsPassageBase(gameObject.BaseId))
					{
						if (dungeonId == 2 && gameObject.BaseId == HohLanternPolicy.Lamp && gameObject.Address != 0 &&
							gameObject.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj)
						{
							uint? arg = null;
							try { arg = ObjectLayoutCompat.Arg((EventObject*)gameObject.Address); }
							catch (Exception) { /* Keep native availability if this optional hint is unreadable. */ }
							floorObjectEvidence = floorObjectEvidence with { LanternArg = arg };
						}
						list4.Add(floorObjectEvidence);
					}
				}
			}
			FullScanCount = FloorObjectEvidenceRefreshPlanner.NextCompletedScanCount(FullScanCount, scanCompleted: true);
			bool materialChanged = Current == null || !Current.Available || !ChestSequenceEqual(Current.Chests, list) || !HoardIndicatorSequenceEqual(Current.HoardIndicators, list2) || !ObjectSequenceEqual(Current.SightTrapIndicators, list3) || !ObjectSequenceEqual(Current.PassageActors, list4);
			long version = FloorObjectEvidenceRefreshPlanner.NextMaterialVersion(Current?.Version ?? 0, Current != null, materialChanged);
			Current = new FloorObjectEvidenceSnapshot(Available: true, version, RefreshCount, DateTime.UtcNow, playerPosition, num, list.ToArray(), list2.ToArray(), list3.ToArray(), list4.ToArray());
			return new FloorObjectEvidenceRefreshResult(Attempted: true, floorObjectEvidenceRefreshDecision.WasInvalidated, materialChanged, ScanCompleted: true, Current);
		}
		catch (Exception value)
		{
			bool flag3 = Current == null || Current.Available;
			long version2 = FloorObjectEvidenceRefreshPlanner.NextMaterialVersion(Current?.Version ?? 0, Current != null, flag3);
			Current = new FloorObjectEvidenceSnapshot(Available: false, version2, RefreshCount, DateTime.UtcNow, playerPosition, num, Array.Empty<FloorChestEvidence>(), Array.Empty<FloorHoardIndicatorEvidence>(), Array.Empty<FloorObjectEvidence>(), Array.Empty<FloorObjectEvidence>());
			if (flag3 || _lastErrorAtMs == 0L || tickCount - _lastErrorAtMs >= 2000)
			{
				_lastErrorAtMs = tickCount;
				Service.Log.Error($"[FloorObjectEvidence] Refresh failed: {value}");
			}
			return new FloorObjectEvidenceRefreshResult(Attempted: true, floorObjectEvidenceRefreshDecision.WasInvalidated, flag3, ScanCompleted: false, Current);
		}
	}

	internal static bool IsSightTrapIndicatorBaseId(uint dungeonId, uint baseId)
	{
		if (baseId >= 2007182 && baseId <= 2007185)
		{
			return true;
		}
		return dungeonId switch
		{
			1u => baseId == 2007186, 
			2u => baseId == 2009504, 
			3u => baseId == 2013284,
			4u => baseId == 2014939, 
			_ => false, 
		};
	}

	public void Dispose()
	{
		IsDisposed = true;
		Current = null;
	}

	private static bool ObjectSequenceEqual(IReadOnlyList<FloorObjectEvidence> left, IReadOnlyList<FloorObjectEvidence> right)
	{
		if (left.Count != right.Count)
		{
			return false;
		}
		for (int i = 0; i < left.Count; i++)
		{
			if (!MaterialEquals(left[i], right[i]))
			{
				return false;
			}
		}
		return true;
	}

	private static bool ChestSequenceEqual(IReadOnlyList<FloorChestEvidence> left, IReadOnlyList<FloorChestEvidence> right)
	{
		if (left.Count != right.Count)
		{
			return false;
		}
		for (int i = 0; i < left.Count; i++)
		{
			if (!MaterialEquals(left[i].Object, right[i].Object) || left[i].Kind != right[i].Kind || left[i].NativeStateAvailable != right[i].NativeStateAvailable || left[i].NativeCompletionKind != right[i].NativeCompletionKind || left[i].State != right[i].State || left[i].Flags != right[i].Flags)
			{
				return false;
			}
		}
		return true;
	}

	private static bool HoardIndicatorSequenceEqual(IReadOnlyList<FloorHoardIndicatorEvidence> left, IReadOnlyList<FloorHoardIndicatorEvidence> right)
	{
		if (left.Count != right.Count)
		{
			return false;
		}
		for (int i = 0; i < left.Count; i++)
		{
			if (!MaterialEquals(left[i].Object, right[i].Object) || left[i].Name != right[i].Name || left[i].ObjectKind != right[i].ObjectKind || left[i].SubKind != right[i].SubKind || left[i].Address != right[i].Address)
			{
				return false;
			}
		}
		return true;
	}

	private static bool MaterialEquals(in FloorObjectEvidence left, in FloorObjectEvidence right)
	{
		if (left.ObjectIndex == right.ObjectIndex && left.GameObjectId == right.GameObjectId && left.EntityId == right.EntityId && left.BaseId == right.BaseId && left.Position == right.Position && left.IsTargetable == right.IsTargetable && left.ObjectKind == right.ObjectKind)
		{
			return left.SharedTimelineState == right.SharedTimelineState && left.LanternArg == right.LanternArg;
		}
		return false;
	}
}
