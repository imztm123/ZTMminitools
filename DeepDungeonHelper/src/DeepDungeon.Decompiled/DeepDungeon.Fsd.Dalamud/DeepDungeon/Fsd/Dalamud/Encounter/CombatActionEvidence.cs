using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal sealed class CombatActionEvidence : IDisposable
{
	internal readonly record struct ActionCall(DateTime At, bool GroundTargeted, ActionType Type, uint ActionId, ulong TargetId, ulong? HardTargetId, ActionManager.UseActionMode? Mode, bool BlockedByMechanic, bool ClientResult, ushort? NewSequence, uint? QueuedActionId, ulong? QueuedTargetId);

	internal readonly record struct EffectReceipt(DateTime At, uint CasterEntityId, byte ActionType, uint ActionId, ulong MainTargetId, uint SourceSequence, uint GlobalSequence, MechanicActionEffectTarget[] Targets);

	private const int ActionCapacity = 256;

	private const int EffectCapacity = 64;

	private readonly EncounterMechanicHost? _host;

	private readonly DateTime _startedAt = DateTime.UtcNow;

	private readonly Queue<ActionCall> _calls = new Queue<ActionCall>(256);

	private readonly Queue<EffectReceipt> _effects = new Queue<EffectReceipt>(64);

	private readonly object _sync = new object();

	private DateTime _lastDroppedCall;

	private DateTime _lastDroppedEffect;

	internal CombatActionEvidence(EncounterMechanicHost? host)
	{
		_host = host;
		_host?.AttachCombatActionEvidence(this);
	}

	internal void Observe(in ActionCall call)
	{
		lock (_sync)
		{
			if (_calls.Count == 256)
			{
				_lastDroppedCall = _calls.Dequeue().At;
			}
			_calls.Enqueue(call);
		}
	}

	internal void Observe(in EffectReceipt effect)
	{
		lock (_sync)
		{
			if (_effects.Count == 64)
			{
				_lastDroppedEffect = _effects.Dequeue().At;
			}
			_effects.Enqueue(effect);
		}
	}

	internal bool HasRejectedTargetedActionSince(ulong targetId, DateTime since)
	{
		if (targetId == 0uL || since == default(DateTime))
		{
			return false;
		}
		lock (_sync)
		{
			bool sawRejectedCall = false;
			foreach (ActionCall call in _calls)
			{
				if (call.At < since || call.BlockedByMechanic || call.Type != ActionType.Action)
				{
					continue;
				}
				if (call.TargetId != targetId && call.HardTargetId != targetId)
				{
					continue;
				}
				if (!call.ClientResult)
				{
					sawRejectedCall = true;
				}
			}
			if (!sawRejectedCall)
			{
				return false;
			}
			foreach (EffectReceipt effect in _effects)
			{
				if (effect.At >= since && effect.MainTargetId == targetId)
				{
					return false;
				}
			}
			return true;
		}
	}

	internal bool HasUnansweredTargetedActionsSince(ulong targetId, DateTime since, int minCalls = 2, bool requireSent = false)
	{
		if (targetId == 0uL || since == default(DateTime) || minCalls <= 0)
		{
			return false;
		}
		lock (_sync)
		{
			if (requireSent && (_lastDroppedCall >= since || _lastDroppedEffect >= since ||
				(_host != null && (!_host.CapturesActionCalls || !_host.CapturesActionEffects)))) return false;
			HashSet<ushort>? sent = null;
			int calls = 0;
			DateTime earliest = DateTime.MaxValue;
			foreach (ActionCall call in _calls)
			{
				if (call.At < since || call.BlockedByMechanic || call.Type != ActionType.Action)
				{
					continue;
				}
				if (call.TargetId != targetId && call.HardTargetId != targetId)
				{
					continue;
				}
				if (requireSent)
				{
					if (!call.ClientResult || call.TargetId != targetId || call.NewSequence is not { } seq || seq == 0 ||
						!(sent ??= new HashSet<ushort>()).Add(seq)) continue;
				}
				calls++;
				if (call.At < earliest)
				{
					earliest = call.At;
				}
			}
			if (calls < minCalls)
			{
				return false;
			}
			foreach (EffectReceipt effect in _effects)
			{
				if (effect.At >= earliest && (effect.MainTargetId == targetId ||
					(requireSent && effect.Targets != null && effect.Targets.Any(t => t.Id == targetId))))
				{
					return false;
				}
			}
			return true;
		}
	}

	internal object Snapshot(DateTime since)
	{
		ActionCall[] calls;
		EffectReceipt[] effects;
		bool callsTruncated;
		bool effectsTruncated;
		lock (_sync)
		{
			calls = _calls.Where((ActionCall call) => call.At >= since).ToArray();
			effects = _effects.Where((EffectReceipt effect) => effect.At >= since).ToArray();
			callsTruncated = _lastDroppedCall >= since;
			effectsTruncated = _lastDroppedEffect >= since;
		}
		return new
		{
			since = since,
			captureStartedAt = _startedAt,
			actionHookAvailable = (_host?.CapturesActionCalls ?? false),
			effectHookAvailable = (_host?.CapturesActionEffects ?? false),
			callsTruncated = callsTruncated,
			effectsTruncated = effectsTruncated,
			calls = calls,
			effects = effects,
			lastActionCheckAtStall = CheckLastTargetedAction(calls)
		};
	}

	private unsafe static object? CheckLastTargetedAction(ActionCall[] calls)
	{
		ActionManager* ptr = ActionManager.Instance();
		if (ptr != null)
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer != null && localPlayer.Address != 0)
			{
				for (int num = calls.Length - 1; num >= 0; num--)
				{
					ActionCall actionCall = calls[num];
					if (actionCall.Type == ActionType.Action && !actionCall.GroundTargeted && actionCall.ActionId != 0)
					{
						ulong targetId = actionCall.TargetId;
						if (targetId != 0L && targetId != 3758096384u)
						{
							IGameObject gameObject = Service.GameObjects.SearchById(actionCall.TargetId);
							if (gameObject != null && gameObject.Address != 0)
							{
								try
								{
									uint adjustedActionId = ptr->GetAdjustedActionId(actionCall.ActionId);
									if (adjustedActionId == 0)
									{
										return null;
									}
									return new
									{
										At = actionCall.At,
										ActionId = actionCall.ActionId,
										adjustedActionId = adjustedActionId,
										TargetId = actionCall.TargetId,
										actionStatus = ptr->GetActionStatus(actionCall.Type, adjustedActionId, actionCall.TargetId, checkRecastActive: true, checkCastingActive: true, null),
										rangeOrSightStatus = ActionManager.GetActionInRangeOrLoS(adjustedActionId, (GameObject*)localPlayer.Address, (GameObject*)gameObject.Address)
									};
								}
								catch (Exception ex)
								{
									return new
									{
										At = actionCall.At,
										ActionId = actionCall.ActionId,
										TargetId = actionCall.TargetId,
										error = ex.Message
									};
								}
							}
						}
					}
				}
				return null;
			}
		}
		return null;
	}

	public void Dispose()
	{
		_host?.DetachCombatActionEvidence(this);
	}
}
