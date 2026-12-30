using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal sealed partial class CombatActionEvidence : IDisposable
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
				if (call.TargetId != targetId)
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
				if (effect.At >= since && Hits(effect, targetId))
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
				if (call.TargetId != targetId)
				{
					continue;
				}
                if (requireSent && (!call.ClientResult || call.NewSequence is null or 0)) continue;
                if (call.NewSequence is { } seq && seq != 0 && !(sent ??= new HashSet<ushort>()).Add(seq)) continue;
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
				if (effect.At >= earliest && Hits(effect, targetId))
				{
					return false;
				}
			}
			return true;
		}
	}

	private static bool Hits(in EffectReceipt effect, ulong target)
    {
        if (effect.MainTargetId == target) return true;
        if (effect.Targets != null)
            foreach (var t in effect.Targets) if (t.Id == target) return true;
        return false;
    }

    // A hard target does not make a self cast an attack. Use authoritative,
    // distinct action effects rather than counting queued and direct calls twice.
    internal bool LiveCaptureAvailable => _host is { CapturesActionCalls:true, CapturesActionEffects:true };

    internal OutputSample ReadOutput(ulong enemy, uint player, DateTime since)
    {
        if (player == 0 || enemy == 0 || enemy == player ||
            (_host != null && (!_host.CapturesActionCalls || !_host.CapturesActionEffects))) return default;
        lock (_sync)
        {
            if (since <= _lastDroppedCall || since <= _lastDroppedEffect) return default;
            bool attempted = false, other = false;
            foreach (var c in _calls)
            {
                if (c.At < since || c.Type != ActionType.Action || c.BlockedByMechanic) continue;
                if (c.TargetId == enemy) attempted = true;
                else if (c.TargetId != player && c.ClientResult && c.NewSequence is > 0) other = true;
            }
            int repeats = 0;
            uint self = 0;
            Span<uint> seen = stackalloc uint[EffectCapacity];
            int count = 0;
            DateTime first = default, last = default;
            foreach (var e in _effects)
            {
                if (e.At < since || e.CasterEntityId != player || e.ActionType != (byte)ActionType.Action) continue;
                if (Hits(e,enemy)) return new(true,attempted,true,false,0,0,0);
                if (e.MainTargetId != player || e.ActionId == 0 ||
                    e.Targets != null && e.Targets.Any(t=>t.Id!=player && t.Id!=0))
                {
                    other = true;
                    continue;
                }
                if (e.GlobalSequence == 0 || seen[..count].Contains(e.GlobalSequence)) continue;
                seen[count++]=e.GlobalSequence;
                if (e.ActionId != self)
                {
                    self = e.ActionId;
                    first = e.At;
                    repeats = 0;
                }
                last = e.At;
                repeats++;
            }
            return new(true,attempted,false,other,self,repeats,(last-first).TotalSeconds);
        }
    }

    internal object Snapshot(DateTime since, ulong enemy = 0)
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
			lastActionCheckAtStall = CheckLastTargetedAction(calls,enemy)
		};
	}

	private unsafe static object? CheckLastTargetedAction(ActionCall[] calls, ulong enemy)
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
						if (targetId != 0L && targetId != 3758096384u && (enemy==0 || targetId==enemy))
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
