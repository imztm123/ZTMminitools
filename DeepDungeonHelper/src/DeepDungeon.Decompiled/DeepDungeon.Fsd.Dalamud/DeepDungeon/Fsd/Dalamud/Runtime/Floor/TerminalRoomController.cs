// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class TerminalRoomController
{
	private readonly RunContext _ctx;

	private readonly NavigationHelper _navHelper;

	private readonly Action<string> _setStatus;

	private readonly Action<string, object> RecordReplayEvent;

	private readonly Action<byte, string> DestroyFloorRuntime;

	private readonly Func<Vector3, Vector3> ResolvePassageWalkingPosition;

	private readonly HashSet<ulong> _resultOpened = new HashSet<ulong>();

	private IGameObject? _resultChest;

	private DateTime _resultNextTick;

	private DateTime _resultStarted;

	private DateTime _resultChestStarted;

	private DateTime _resultNextInteract;

	private DateTime _resultInteractedAt;

	private bool _resultEntered;

	private ulong _resultAltarInteractedId;

	private long _resultAltarCompletionBefore;

	private ulong _resultExitBefore;

	private bool _resultAltarComplete;

	private ulong _potdRewardId;

	private uint _potdRewardEntityId;

	private TerminalRewardProfile _potdRewardProfile;

	private Vector3 _potdRewardPosition;

	private int? _potdRewardCountBefore;

	private long _potdRewardCompletionBefore;

	private DateTime _potdRewardBoundAt;

	private DateTime _potdRewardDispatchedAt;

	private DateTime _potdAtRewardRegion;

	private DateTime _terminalTransferStarted;

	private DateTime _terminalTransferNextTick;

	private DateTime _terminalTransferNextInteract;

	private bool _terminalTransferLandingObserved;

	private DateTime _eoPassageMissingSince;
	private DateTime _eoTerminalTransferStarted;

	private DateTime _eoTerminalTransferNextTick;

	private DateTime _eoTerminalTransferArrivedAt;

	private bool _eoTerminalTransferArrivedLogged;

	private string Status
	{
		set
		{
			_setStatus(value);
		}
	}

	public TerminalRoomController(RunContext context, NavigationHelper navigation, Action<string> setStatus, Action<string, object> record, Action<byte, string> endFloor, Func<Vector3, Vector3> walkingPosition)
	{
		_ctx = context;
		_navHelper = navigation;
		_setStatus = setStatus;
		RecordReplayEvent = record;
		DestroyFloorRuntime = endFloor;
		ResolvePassageWalkingPosition = walkingPosition;
	}

	public unsafe void UpdateResultRoom()
	{
		RunContext ctx = _ctx;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _resultNextTick)
		{
			return;
		}
		_resultNextTick = utcNow.AddMilliseconds(500.0);
		if (!_resultEntered)
		{
			DestroyFloorRuntime(ctx.Duty.Floor, "result-room");
			_resultEntered = true;
			ctx.TerminalRoomObserved = true;
			_resultStarted = utcNow;
			RecordReplayEvent("result-room-entered", new
			{
				floor = ctx.Duty.Floor,
				dungeonId = ctx.Duty.DungeonId,
				player = new
				{
					localPlayer.Position.X,
					localPlayer.Position.Y,
					localPlayer.Position.Z
				},
				objects = Service.GameObjects.Select((IGameObject obj) => new
				{
					GameObjectId = obj.GameObjectId,
					BaseId = obj.BaseId,
					kind = obj.ObjectKind.ToString(),
					IsTargetable = obj.IsTargetable,
					name = obj.Name.TextValue,
					position = new
					{
						obj.Position.X,
						obj.Position.Y,
						obj.Position.Z
					}
				}).ToArray()
			});
			Service.Log.Info("[ResultRoom] Native result floor entered; random-room graph, combat and passage disabled.");
		}
		FarmingPlan? farmingPlan = ctx.FarmingPlan;
		if ((object)farmingPlan != null && farmingPlan.StopsForTerminalReview)
		{
			_navHelper.Cancel();
			ctx.Navigator.CancelAll();
			ctx.TerminalReviewRequested = true;
			string statusLine = (Status = $"已到达{ctx.Duty.Floor}层；停止并保留终局房间，等待地图／奖励物件验收。");
			ctx.StatusLine = statusLine;
			RecordReplayEvent("result-room-diagnostic-stop", new
			{
				floor = ctx.Duty.Floor,
				opened = _resultOpened.Count
			});
			Service.Log.Info($"[ResultRoom] Diagnostic boundary reached: floor={ctx.Duty.Floor}; retained room before reward navigation/interaction.");
		}
		else
		{
			if (Service.Condition[ConditionFlag.InCombat] || localPlayer.IsCasting)
			{
				return;
			}
			if (Potd200RewardPolicy.IsTerminal(ctx.Duty.DungeonId, ctx.Duty.Floor))
			{
				UpdatePotd200(utcNow);
				return;
			}
			if (ResultAltarPolicy.TryGet(ctx.Duty.DungeonId, ctx.Duty.Floor, out var profile))
			{
				UpdateResultAltar(profile, utcNow);
				return;
			}
			if (_resultChest != null)
			{
				IGameObject gameObject = Service.GameObjects.FirstOrDefault((IGameObject obj) => obj.GameObjectId == _resultChest.GameObjectId && obj.EntityId == _resultChest.EntityId && obj.BaseId == _resultChest.BaseId);
				if (gameObject == null)
				{
					StopResultReview("奖励箱在确认原生开启状态前消失；请验收100层物件与奖励。", utcNow);
					return;
				}
				Treasure* address = (Treasure*)gameObject.Address;
				if (_resultInteractedAt != default(DateTime) && (int)address->State >= 2)
				{
					_resultOpened.Add(gameObject.GameObjectId);
					RecordReplayEvent("result-chest-opened", new
					{
						GameObjectId = gameObject.GameObjectId,
						BaseId = gameObject.BaseId,
						state = (byte)address->State,
						flags = (byte)address->Flags
					});
					Service.Log.Info($"[ResultRoom] Reward coffer opened id={gameObject.GameObjectId}, baseId={gameObject.BaseId}, state={address->State}; inventory receipt/exit still require live verification");
					_resultChest = null;
					_resultInteractedAt = default;
					_resultStarted = utcNow;
				}
				else if ((utcNow - ((_resultInteractedAt == default(DateTime)) ? _resultChestStarted : _resultInteractedAt)).TotalSeconds > 60.0)
				{
					StopResultReview("奖励箱导航／开启逾时；已保留100层现场。", utcNow);
					return;
				}
			}
			if (_resultChest == null)
			{
				float num = float.MaxValue;
				foreach (IGameObject gameObject2 in Service.GameObjects)
				{
					if (gameObject2.ObjectKind != global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Treasure || !gameObject2.IsTargetable || _resultOpened.Contains(gameObject2.GameObjectId))
					{
						continue;
					}
					Treasure* address2 = (Treasure*)gameObject2.Address;
					if (address2->State == Treasure.TreasureState.Unopened)
					{
						float num2 = Vector3.DistanceSquared(localPlayer.Position, gameObject2.Position);
						if (num2 < num)
						{
							num = num2;
							_resultChest = gameObject2;
						}
					}
				}
				if (_resultChest == null)
				{
					Status = "100层：等待奖励箱物件";
					if ((utcNow - _resultStarted).TotalSeconds >= 10.0)
					{
						StopResultReview($"100层已确认开启 {_resultOpened.Count} 个奖励箱；请验收奖励与出口，探索已停止并保留现场。", utcNow);
					}
					return;
				}
				_resultChestStarted = utcNow;
			}
			NavigationState navigationState = _navHelper.Navigate(_resultChest.Position, localPlayer.Position, 2.5f);
			Status = $"100层：前往奖励箱 {_resultChest.BaseId}";
			switch (navigationState)
			{
			case NavigationState.StuckGiveUp:
			case NavigationState.Failed:
				StopResultReview("奖励房导航失败；请验收100层地图。", utcNow);
				break;
			case NavigationState.Arrived:
				if (!(utcNow < _resultNextInteract))
				{
					_resultNextInteract = utcNow.Add(InteractionTiming.GetRetryInterval());
					GameInteraction.InteractWith(_resultChest, 3f, force: false, out string failure, out bool dispatched);
					if (dispatched && _resultInteractedAt == default(DateTime))
					{
						_resultInteractedAt = utcNow;
					}
					RecordReplayEvent("result-chest-interaction", new { _resultChest.GameObjectId, _resultChest.BaseId, dispatched, failure });
				}
				break;
			}
		}
	}

	private void UpdateResultAltar(ResultAltarProfile profile, DateTime now)
	{
		RunContext ctx = _ctx;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || _resultAltarComplete)
		{
			return;
		}
		IGameObject gameObject = Service.GameObjects.FirstOrDefault((IGameObject obj) => obj.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && obj.BaseId == profile.BaseId);
		IGameObject gameObject2 = Service.GameObjects.FirstOrDefault((IGameObject obj) => obj.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && obj.BaseId == 2005809 && obj.IsTargetable);
		if (gameObject != null && ResultAltarPolicy.CanConfirm(in profile, _resultAltarInteractedId, gameObject.GameObjectId, gameObject.IsTargetable, _resultAltarCompletionBefore, ctx.DutyCompletionSequence, _resultExitBefore, gameObject2?.GameObjectId ?? 0, ctx.DutyFailureObserved))
		{
			_resultAltarComplete = true;
			bool flag = ctx.Duty.DungeonId == DungeonCatalog.HeavenOnHigh.DutyDungeonId || (ctx.FarmingPlan?.HoldAfterClear ?? false);
			FinishResult(flag);
			RecordReplayEvent("result-altar-completed", new
			{
				GameObjectId = gameObject.GameObjectId,
				BaseId = gameObject.BaseId,
				before = _resultAltarCompletionBefore,
				after = ctx.DutyCompletionSequence,
				evidence = profile.Evidence.ToString(),
				exitBefore = _resultExitBefore,
				exitNow = gameObject2?.GameObjectId
			});
			Service.Log.Info($"[ResultRoom] Dungeon {ctx.Duty.DungeonId} altar {gameObject.BaseId} confirmed by {profile.Evidence}; stayInDuty={flag}.");
		}
		else if ((now - _resultStarted).TotalSeconds > 60.0)
		{
			StopResultReview("100层祭坛导航／完成确认逾时；已保留现场。", now);
		}
		else if (gameObject == null || !gameObject.IsTargetable)
		{
			Status = "100层：等待祭坛物件／完成事件";
		}
		else if (_resultAltarInteractedId != 0L && gameObject.GameObjectId != _resultAltarInteractedId)
		{
			StopResultReview("100层祭坛身份在互动后改变；已保留现场。", now);
		}
		else
		{
			if (Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent])
			{
				return;
			}
			NavigationState navigationState = _navHelper.Navigate(ResolvePassageWalkingPosition(gameObject.Position), localPlayer.Position, 2.5f);
			string statusLine = (Status = "100层：前往小型祭坛");
			ctx.StatusLine = statusLine;
			switch (navigationState)
			{
			case NavigationState.StuckGiveUp:
			case NavigationState.Failed:
				StopResultReview("100层祭坛导航失败；已保留现场。", now);
				break;
			case NavigationState.Arrived:
			{
				if (now < _resultNextInteract)
				{
					break;
				}
				_resultNextInteract = now.Add(InteractionTiming.GetRetryInterval());
				long dutyCompletionSequence = ctx.DutyCompletionSequence;
				ulong resultExitBefore = gameObject2?.GameObjectId ?? 0;
				GameInteraction.InteractWith(gameObject, 3f, force: false, out string failure, out bool dispatched);
				if (dispatched)
				{
					if (_resultAltarInteractedId == 0L)
					{
						_resultAltarInteractedId = gameObject.GameObjectId;
						_resultAltarCompletionBefore = dutyCompletionSequence;
						_resultExitBefore = resultExitBefore;
					}
					_navHelper.Cancel();
				}
				RecordReplayEvent("result-altar-interaction", new
				{
					GameObjectId = gameObject.GameObjectId,
					BaseId = gameObject.BaseId,
					dispatched = dispatched,
					failure = failure,
					completionBefore = dutyCompletionSequence
				});
				Service.Log.Info($"[ResultRoom] Dungeon {ctx.Duty.DungeonId} altar interaction: id={gameObject.GameObjectId}, dispatched={dispatched}, reason={failure}; awaiting {profile.Evidence}.");
				break;
			}
			}
		}
	}

	private void FinishResult(bool stayInDuty)
	{
		_navHelper.Cancel();
		_ctx.Navigator.CancelAll();
		_ctx.TerminalRewardsRequired = false;
		if (!_ctx.DutyCompletionObserved)
		{
			_ctx.MarkDutyCompleted();
		}
		_ctx.TerminalStayRequested = stayInDuty;
		RunContext ctx = _ctx;
		string statusLine = (Status = (stayInDuty ? $"{_ctx.Duty.Floor} 层奖励已领取，探索结束。" : "100层祭坛互动完成；正常退本。"));
		ctx.StatusLine = statusLine;
	}

	private void StopResultReview(string message, DateTime now)
	{
		_navHelper.Cancel();
		RunContext ctx = _ctx;
		string statusLine = (Status = message);
		ctx.StatusLine = statusLine;
		_ctx.StatusIsError = true;
		RecordReplayEvent("result-room-review-required", new
		{
			message = message,
			at = now,
			opened = _resultOpened.ToArray(),
			objects = Service.GameObjects.Select((IGameObject obj) => new
			{
				GameObjectId = obj.GameObjectId,
				BaseId = obj.BaseId,
				kind = obj.ObjectKind.ToString(),
				IsTargetable = obj.IsTargetable,
				name = obj.Name.TextValue,
				position = new
				{
					obj.Position.X,
					obj.Position.Y,
					obj.Position.Z
				}
			}).ToArray()
		});
		Service.Log.Info("[ResultRoom] " + message);
	}

	private void UpdatePotd200(DateTime now)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		IGameObject gameObject = null;
		float num = float.MaxValue;
		foreach (IGameObject gameObject2 in Service.GameObjects)
		{
			if (gameObject2.ObjectKind != global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj || !Potd200RewardPolicy.TryGet(gameObject2.BaseId, out var _))
			{
				continue;
			}
			if (_potdRewardId != 0L)
			{
				if (gameObject2.GameObjectId == _potdRewardId && gameObject2.EntityId == _potdRewardEntityId && gameObject2.BaseId == _potdRewardProfile.BaseId)
				{
					gameObject = gameObject2;
				}
			}
			else if (gameObject2.IsTargetable && !_resultOpened.Contains(gameObject2.GameObjectId))
			{
				float num2 = Vector3.DistanceSquared(localPlayer.Position, gameObject2.Position);
				if (num2 < num)
				{
					num = num2;
					gameObject = gameObject2;
				}
			}
		}
		bool flag;
		int count;
		int num3;
		if (_potdRewardDispatchedAt != default(DateTime))
		{
			flag = DeepDungeonLootTracker.TryGetItemCount(_potdRewardProfile.ItemId, out count, out string _);
			if (flag)
			{
				int? potdRewardCountBefore = _potdRewardCountBefore;
				if (potdRewardCountBefore.HasValue)
				{
					int valueOrDefault = potdRewardCountBefore.GetValueOrDefault();
					num3 = ((count > valueOrDefault) ? 1 : 0);
					goto IL_0135;
				}
			}
			num3 = 0;
			goto IL_0135;
		}
		if (_potdRewardId == 0L && gameObject != null)
		{
			_potdRewardId = gameObject.GameObjectId;
			_potdRewardEntityId = gameObject.EntityId;
			_potdRewardPosition = gameObject.Position;
			Potd200RewardPolicy.TryGet(gameObject.BaseId, out _potdRewardProfile);
			_potdRewardBoundAt = now;
			RecordReplayEvent("result-reward-bound", new
			{
				GameObjectId = gameObject.GameObjectId,
				EntityId = gameObject.EntityId,
				BaseId = gameObject.BaseId,
				ItemId = _potdRewardProfile.ItemId,
				position = new
				{
					gameObject.Position.X,
					gameObject.Position.Y,
					gameObject.Position.Z
				}
			});
		}
		if (_potdRewardId != 0L)
		{
			if ((now - _potdRewardBoundAt).TotalSeconds > 180.0)
			{
				StopResultReview("200层：奖励物件接近逾时；已保留现场。", now);
				return;
			}
			if (gameObject != null)
			{
				_potdRewardPosition = gameObject.Position;
			}
			NavigationState navigationState = _navHelper.Navigate(_potdRewardPosition, localPlayer.Position, 2.5f);
			string error = (Status = (_ctx.StatusLine = $"200层：前往奖励 {_potdRewardProfile.BaseId}"));
			if (navigationState == NavigationState.StuckGiveUp || navigationState == NavigationState.Failed)
			{
				StopResultReview("200层：奖励导航失败；已保留现场。", now);
			}
			if (gameObject != null && gameObject.IsTargetable && navigationState == NavigationState.Arrived && !(now < _resultNextInteract) && !Service.Condition[ConditionFlag.OccupiedInEvent] && !Service.Condition[ConditionFlag.OccupiedInQuestEvent] && !Service.Condition[ConditionFlag.OccupiedInCutSceneEvent])
			{
				int? num4 = (DeepDungeonLootTracker.TryGetItemCount(_potdRewardProfile.ItemId, out int count2, out error) ? new int?(count2) : ((int?)null));
				long dutyCompletionSequence = _ctx.DutyCompletionSequence;
				_resultNextInteract = now.Add(InteractionTiming.GetRetryInterval());
				GameInteraction.InteractWith(gameObject, 3f, force: false, out string failure, out bool dispatched);
				if (dispatched)
				{
					_potdRewardCountBefore = num4;
					_potdRewardCompletionBefore = dutyCompletionSequence;
					_potdRewardDispatchedAt = now;
					_navHelper.Cancel();
					Status = (_ctx.StatusLine = "200层：等待领奖确认");
				}
				RecordReplayEvent("result-reward-interaction", new
				{
					GameObjectId = gameObject.GameObjectId,
					BaseId = gameObject.BaseId,
					ItemId = _potdRewardProfile.ItemId,
					before = num4,
					completionBefore = dutyCompletionSequence,
					sent = dispatched,
					failure = failure
				});
			}
			return;
		}
		if (_resultOpened.Count > 0)
		{
			FinishResult(stayInDuty: true);
			return;
		}
		NavigationState navigationState2 = _navHelper.Navigate(Potd200RewardPolicy.Approach, localPlayer.Position, new NavigationRange(8f, NavigationDistanceMetric.Spatial));
		Status = (_ctx.StatusLine = "200层：沿终局阶梯前往奖励区，等待物件载入");
		switch (navigationState2)
		{
		case NavigationState.StuckGiveUp:
		case NavigationState.Failed:
			StopResultReview("200层：终局阶梯导航失败；已保留现场。", now);
			break;
		default:
			_potdAtRewardRegion = default;
			break;
		case NavigationState.Arrived:
			if (_potdAtRewardRegion == default(DateTime))
			{
				_potdAtRewardRegion = now;
			}
			if ((now - _potdAtRewardRegion).TotalSeconds > 45.0)
			{
				StopResultReview("200层：已到奖励区，仍未观察到可领取奖励；已保留现场。", now);
			}
			break;
		}
		return;
		IL_0135:
		bool flag2 = (byte)num3 != 0;
		bool flag3 = gameObject != null && !gameObject.IsTargetable && _ctx.DutyCompletionSequence > _potdRewardCompletionBefore;
		if (!_ctx.DutyFailureObserved && (flag2 | flag3))
		{
			_resultOpened.Add(_potdRewardId);
			RecordReplayEvent("result-reward-received", new
			{
				actorId = _potdRewardId,
				BaseId = _potdRewardProfile.BaseId,
				ItemId = _potdRewardProfile.ItemId,
				before = _potdRewardCountBefore,
				after = (flag ? new int?(count) : ((int?)null)),
				completionBefore = _potdRewardCompletionBefore,
				completionNow = _ctx.DutyCompletionSequence,
				evidence = (flag2 ? "inventory-increase" : "duty-completion-and-reward-consumed")
			});
			_potdRewardId = 0uL;
			_potdRewardDispatchedAt = default;
		}
		else if ((now - _potdRewardDispatchedAt).TotalSeconds > 60.0)
		{
			StopResultReview("200层：尚未确认奖励领取；已保留现场。", now);
		}
	}

	public unsafe bool TryUpdatePt99ResultTransfer(InstanceContentDeepDungeon* dd)
	{
		if (!Pt99TransitionPolicy.CanApproach(dd->DeepDungeonId, dd->Floor, Service.Condition[ConditionFlag.InCombat], _ctx.Duty.PassageOpen))
		{
			return false;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _terminalTransferNextTick)
		{
			return _terminalTransferStarted != default(DateTime);
		}
		_terminalTransferNextTick = utcNow.AddMilliseconds(500.0);
		IGameObject gameObject = null;
		IGameObject gameObject2 = null;
		foreach (IGameObject gameObject3 in Service.GameObjects)
		{
			if (gameObject3.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && gameObject3.BaseId == 2014940 && gameObject3.IsTargetable)
			{
				gameObject = gameObject3;
			}
			else if (gameObject3.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && gameObject3.BaseId == 2014756)
			{
				gameObject2 = gameObject3;
			}
		}
		if (gameObject == null && _terminalTransferStarted == default(DateTime))
		{
			return false;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return false;
		}
		if (_terminalTransferStarted == default(DateTime))
		{
			if (gameObject == null)
			{
				return false;
			}
			DestroyFloorRuntime(dd->Floor, "pt99-result-transfer");
			_terminalTransferStarted = utcNow;
			Service.Log.Info($"[PT99.Transfer] Post-boss portal observed: id={gameObject.GameObjectId}, baseId={gameObject.BaseId}, position={gameObject.Position}; awaiting native floor100 after interaction.");
			RecordReplayEvent("pt99-result-portal-observed", new
			{
				floor = dd->Floor,
				GameObjectId = gameObject.GameObjectId,
				BaseId = gameObject.BaseId,
				position = new
				{
					gameObject.Position.X,
					gameObject.Position.Y,
					gameObject.Position.Z
				}
			});
		}
		if ((utcNow - _terminalTransferStarted).TotalSeconds > 60.0)
		{
			StopResultReview("99层通关后前往终局房间逾时；已保留副本，请检查传送物件。", utcNow);
			return true;
		}
		if (localPlayer.IsCasting || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.Jumping] || Service.Condition[ConditionFlag.Jumping61])
		{
			_navHelper.Cancel();
			return true;
		}
		if (gameObject2 != null && (_terminalTransferLandingObserved || Pt99TransitionPolicy.OnPassageSide((gameObject == null) ? float.PositiveInfinity : Vector3.Distance(localPlayer.Position, gameObject.Position), Vector3.Distance(localPlayer.Position, gameObject2.Position))))
		{
			if (!_terminalTransferLandingObserved)
			{
				_terminalTransferLandingObserved = true;
				_navHelper.Cancel();
				Service.Log.Info($"[PT99.Transfer] Jump landing observed at {localPlayer.Position}; approaching passage {gameObject2.GameObjectId} at {gameObject2.Position}.");
				RecordReplayEvent("pt99-result-jump-landing", new
				{
					GameObjectId = gameObject2.GameObjectId,
					BaseId = gameObject2.BaseId,
					player = new
					{
						localPlayer.Position.X,
						localPlayer.Position.Y,
						localPlayer.Position.Z
					},
					passage = new
					{
						gameObject2.Position.X,
						gameObject2.Position.Y,
						gameObject2.Position.Z
					}
				});
			}
			NavigationState navigationState = _navHelper.Navigate(ResolvePassageWalkingPosition(gameObject2.Position), localPlayer.Position, 0.5f);
			Status = (_ctx.StatusLine = "99层已通关：跨越峡谷后前往传送装置，等待100层");
			if (navigationState == NavigationState.StuckGiveUp || navigationState == NavigationState.Failed)
			{
				StopResultReview("99层跨越峡谷后的传送装置导航失败；已保留副本。", utcNow);
			}
			return true;
		}
		if (gameObject == null || _terminalTransferLandingObserved)
		{
			return true;
		}
		NavigationState navigationState2 = _navHelper.Navigate(gameObject.Position, localPlayer.Position, 2.5f);
		Status = (_ctx.StatusLine = "99层已通关：前往终局房间传送物件");
		switch (navigationState2)
		{
		case NavigationState.StuckGiveUp:
		case NavigationState.Failed:
			StopResultReview("99层终局房间传送物件导航失败；已保留副本。", utcNow);
			return true;
		case NavigationState.Arrived:
			if (!(utcNow < _terminalTransferNextInteract))
			{
				_terminalTransferNextInteract = utcNow.Add(InteractionTiming.GetRetryInterval());
				GameInteraction.InteractWith(gameObject, 3f, force: false, out string failure, out bool dispatched);
				if (dispatched)
				{
					_navHelper.Cancel();
				}
				Service.Log.Info($"[PT99.Transfer] Portal interaction: id={gameObject.GameObjectId}, dispatched={dispatched}, reason={failure}; waiting for native result floor.");
				RecordReplayEvent("pt99-result-portal-interaction", new { gameObject.GameObjectId, gameObject.BaseId, dispatched, failure });
				return true;
			}
			goto default;
		default:
			return true;
		}
	}

	public unsafe bool TryUpdateEo99ResultTransfer(InstanceContentDeepDungeon* dd)
	{
		if (!Eo99TransitionPolicy.CanApproach(dd->DeepDungeonId, dd->Floor, Service.Condition[ConditionFlag.InCombat], _ctx.Duty.PassageOpen))
		{
			_eoPassageMissingSince = default;
			return false;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _eoTerminalTransferNextTick)
		{
			return _eoTerminalTransferStarted != default || _eoPassageMissingSince != default;
		}
		_eoTerminalTransferNextTick = utcNow.AddMilliseconds(500.0);
		IGameObject gameObject = null;
		foreach (IGameObject gameObject2 in Service.GameObjects)
		{
			if (gameObject2.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && gameObject2.BaseId == Eo99TransitionPolicy.PassageBaseId)
			{
				gameObject = gameObject2;
				break;
			}
		}
		if (gameObject == null)
		{
			if (_eoPassageMissingSince == default)
			{
				_eoPassageMissingSince = utcNow;
				_navHelper.Cancel();
				RecordReplayEvent("eo99-result-passage-missing", new
				{
					expected = Eo99TransitionPolicy.PassageBaseId,
					objects = Service.GameObjects.Where(o => o.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj)
						.Select(o => new { o.BaseId, o.IsTargetable }).ToArray()
				});
			}
			Status = _ctx.StatusLine = "99层传送已开启，等待终局传送装置。";
			if (Eo99TransitionPolicy.WaitExpired(_eoTerminalTransferStarted, _eoPassageMissingSince, utcNow))
				StopResultReview("99层未找到终局传送装置，已保留副本，请手动检查。", utcNow);
			return true;
		}
		_eoPassageMissingSince = default;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return true;
		}
		RunContext ctx = _ctx;
		if (_eoTerminalTransferStarted == default(DateTime))
		{
			DestroyFloorRuntime(dd->Floor, "eo99-result-transfer");
			_navHelper.Cancel();
			_eoTerminalTransferStarted = utcNow;
			_eoTerminalTransferArrivedAt = default(DateTime);
			_eoTerminalTransferArrivedLogged = false;
			Status = (ctx.StatusLine = "99层已通关：前往传送装置，等待100层");
			Service.Log.Info($"[EO] 99->100 passage observed: id={gameObject.GameObjectId}, baseId={gameObject.BaseId}, position={gameObject.Position}; awaiting native floor 100.");
			RecordReplayEvent("eo99-result-passage-observed", new
			{
				floor = dd->Floor,
				GameObjectId = gameObject.GameObjectId,
				BaseId = gameObject.BaseId,
				position = new
				{
					gameObject.Position.X,
					gameObject.Position.Y,
					gameObject.Position.Z
				}
			});
		}
		if ((utcNow - _eoTerminalTransferStarted).TotalSeconds > 60.0)
		{
			StopResultReview("99层通关后前往终局房间逾时；已保留副本，请检查传送装置。", utcNow);
			return true;
		}
		if (localPlayer.IsCasting || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.Jumping] || Service.Condition[ConditionFlag.Jumping61])
		{
			_navHelper.Cancel();
			return true;
		}
		NavigationState navigationState = _navHelper.Navigate(ResolvePassageWalkingPosition(gameObject.Position), localPlayer.Position, 0.5f);
		Status = (ctx.StatusLine = "99层已通关：前往传送装置，等待100层");
		if (navigationState == NavigationState.StuckGiveUp || navigationState == NavigationState.Failed)
		{
			if (_eoTerminalTransferStarted != default(DateTime))
			{
				Service.Log.Warning($"[EO] 99->100 passage navigation failed state={navigationState}; keeping duty for review.");
			}
			StopResultReview("99层终局传送装置导航失败；已保留副本。", utcNow);
			return true;
		}
		if (navigationState == NavigationState.Arrived)
		{
			if (_eoTerminalTransferArrivedAt == default(DateTime))
			{
				_eoTerminalTransferArrivedAt = utcNow;
			}
			if (!_eoTerminalTransferArrivedLogged)
			{
				_eoTerminalTransferArrivedLogged = true;
				Service.Log.Info($"[EO] 99->100 passage reached: id={gameObject.GameObjectId}, player={localPlayer.Position}; awaiting native floor 100.");
				RecordReplayEvent("eo99-result-passage-reached", new
				{
					GameObjectId = gameObject.GameObjectId,
					BaseId = gameObject.BaseId,
					player = new
					{
						localPlayer.Position.X,
						localPlayer.Position.Y,
						localPlayer.Position.Z
					}
				});
			}
		}
		return true;
	}
}
