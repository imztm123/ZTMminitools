#nullable enable
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum PartnerResponse { None, Hold, Released, Reevaluate }

internal sealed class PartnerStallGuard
{
    private DateTime _start, _lastNotice;
    private ulong _enemy, _partner;
    private string? _team;
    private bool _spent;
    private DateTime _nextRosterCheck, _nextError;
    private DateTime _nextTrace;
    private bool? _loaded, _targetable;
    private uint? _peerJob;
    internal bool Holding => _start != default && !_spent;

    internal void Reset()
    {
        _start = default;
        _spent = false;
        _enemy = _partner = 0;
        _team = null;
        _loaded = _targetable = null;
        _peerJob = null;
        _nextRosterCheck = default;
    }

    internal static bool Eligible(FarmingPlan? plan, uint job, bool normal, bool live, bool busy) =>
        plan is { IsTeam: true, EmergencyTakeover: false } && job == 38 && normal && live && !busy;

    internal PartnerResponse Observe(PartnerSample sample, ulong enemy, bool verified, string roster, DateTime now)
    {
        if (enemy == 0 || !verified || !sample.Repeated || string.IsNullOrEmpty(roster) ||
            _start != default && (_enemy != enemy || _partner != sample.Target || _team != roster || now < _start))
        {
            bool wasHeld = Holding;
            Reset();
            return wasHeld ? PartnerResponse.Released : PartnerResponse.None;
        }
        if (_start == default)
        {
            _start = now;
            _enemy = enemy;
            _partner = sample.Target;
            _team = roster;
        }
        if (_spent) return PartnerResponse.None;
        if (now - _start < TimeSpan.FromSeconds(6)) return PartnerResponse.Hold;
        _spent = true;
        return PartnerResponse.Reevaluate;
    }

    private static bool Has(IPlayerCharacter player, uint id)
    {
        foreach (var s in player.StatusList)
            if (s.StatusId == id) return true;
        return false;
    }

    // Called only while the movement planner is already holding safely. No rotations,
    // targeting, movement, action dispatch or offset changes are made by this check.
    internal PartnerResponse Check(RunContext ctx, CombatActionEvidence? evidence, ulong enemy,
        DateTime since, DateTime now, Action<string,object> record)
    {
        try { return Inspect(ctx,evidence,enemy,since,now,record); }
        catch (Exception ex)
        {
            // Never let an unavailable party object replace combat navigation.
            bool active=Holding;
            Reset();
            if (now>=_nextError)
            {
                _nextError=now.AddSeconds(30);
                record("combat-partner-stall",new {stage="unavailable",complete=false,error=ex.GetType().Name});
            }
            return active ? PartnerResponse.Released : PartnerResponse.None;
        }
    }

    private unsafe PartnerResponse Inspect(RunContext ctx, CombatActionEvidence? evidence, ulong enemy,
        DateTime since, DateTime now, Action<string,object> record)
    {
        var plan = ctx.FarmingPlan;
        if (plan?.IsTeam != true || Service.LocalPlayer is not {IsDead:false} player ||
            player.ClassJob.RowId != 38 || evidence == null)
            return Observe(default,enemy,false,"",now);
        var manager = ActionManager.Instance();
        bool busy = player.IsCasting || Service.Condition[ConditionFlag.Casting] || Service.Condition[ConditionFlag.Casting87] ||
            manager == null || manager->ActionQueued || manager->AnimationLock > 0.05f ||
            MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked;
        bool normal = DeepDungeonFloorClassifier.Classify(ctx.Duty.DungeonId,ctx.Duty.Floor) == DeepDungeonFloorKind.Mob;
        bool live = ctx.Duty.IsInDuty && !ctx.Duty.IsTransitioning && !ctx.Duty.StateReadFailed && !ctx.StatusIsError &&
            !ctx.DutyFailureObserved && !ctx.DutyCompletionObserved && plan.DungeonId == ctx.Duty.DungeonId;
        if (!Eligible(plan, player.ClassJob.RowId, normal, live, busy))
            return Observe(default,enemy,false,"",now);

        var sample = evidence.ReadPartner(enemy,player.EntityId,since,now);
        if (!sample.Repeated) return Observe(sample,enemy,false,"",now);
        if (Holding && _enemy == enemy && sample.Target == _partner && now < _nextRosterCheck &&
            now >= _start && now - _start < TimeSpan.FromSeconds(6)) return PartnerResponse.Hold;
        if (_spent && _enemy == enemy && _partner == sample.Target) return PartnerResponse.None;
        if (!TeamRoster.TryRead(plan.Mode,plan.FixedParty.Role,out var roster,out _) ||
            roster.Key != plan.TeamRoster || roster.Count != plan.MemberCount || roster.Index != plan.MemberIndex)
            return Observe(default,enemy,false,"",now);
        var party = Service.PartyList;
        int index = -1;
        for (int i=0; i<party.Length; ++i)
        {
            if (party[i]?.EntityId != sample.Target) continue;
            if (index != -1) return Observe(default,enemy,false,"",now);
            index = i;
        }
        if (index < 0 || party[index] is not { } peer || peer.ContentId == 0 ||
            (ulong)peer.ContentId == Service.PlayerState.ContentId)
            return Observe(default,enemy,false,"",now);
        var actor = Service.GameObjects.SearchById(sample.Target) as IPlayerCharacter;
        if (actor != null && (actor.GameObjectId != sample.Target || actor.EntityId != peer.EntityId || actor.Address == 0))
            return Observe(default,enemy,false,"",now);
        bool loaded = actor != null;
        uint? job = peer.ClassJob.RowId == 0 ? null : peer.ClassJob.RowId;
        bool? targetable = actor?.IsTargetable;
        bool changed = Holding && (_loaded != loaded || _peerJob != job || _targetable != targetable);
        _loaded = loaded;
        _targetable = targetable;
        _peerJob = job;
        _nextRosterCheck = now.AddMilliseconds(200);
        bool ownBuff=Has(player,1823);
        bool? partnerBuff=actor == null ? null : Has(actor,1824);
        var response=Observe(sample,enemy,!changed && !ownBuff && partnerBuff!=true && actor?.IsDead!=true,roster.Key,now);
        if (response == PartnerResponse.None) return response;
        bool initial = response == PartnerResponse.Hold && _start == now;
        if (initial && now-_lastNotice >= TimeSpan.FromSeconds(45))
        {
            _lastNotice=now;
            Service.Chat?.Print(L10n.Text("[深宫引路人] 闭式舞姿连续失败，未检测到对敌攻击。请检查循环的自动舞伴设置。",
                "[DDH] Closed Position keeps failing and no enemy attacks were detected. Check auto-partner in your rotation."));
        }
        if (response == PartnerResponse.Hold && (!initial || now < _nextTrace)) return response;
        if (initial) _nextTrace = now.AddSeconds(5);

        uint? status=null;
        int? rangeOrSight=null;
        if (actor != null && player.Address != 0)
        {
            try
            {
                uint adjusted=manager->GetAdjustedActionId(CombatActionEvidence.ClosedPosition);
                if (adjusted != 0)
                {
                    status=manager->GetActionStatus(ActionType.Action,adjusted,sample.Target,true,true,null);
                    rangeOrSight=(int)ActionManager.GetActionInRangeOrLoS(adjusted,(GameObject*)player.Address,(GameObject*)actor.Address);
                }
            }
            catch (Exception) { /* Missing live observations stay unknown. */ }
        }
        var pos=player.Position;
        Vector3? other=actor?.Position;
        record("combat-partner-stall",new {
            stage = initial ? "detected" : response.ToString(), floor=ctx.Duty.Floor,
            job=player.ClassJob.RowId, role=plan.FixedParty.Role.ToString(), targetJob=job,
            targetRole=index == (int)party.PartyLeaderIndex ? "Leader" : "Member",
            targetType="party", actionId=CombatActionEvidence.ClosedPosition, failures=sample.Failures, complete=sample.Complete,
            targetLoaded=loaded, targetable, playerY=pos.Y, targetY=other?.Y,
            distanceKnown=other.HasValue, targetStateKnown=partnerBuff.HasValue, checkKnown=status.HasValue && rangeOrSight.HasValue,
            distanceXZ=other is {} p ? (float?)new Vector2(pos.X-p.X,pos.Z-p.Z).Length() : null,
            distance3D=other is {} q ? (float?)Vector3.Distance(pos,q) : null,
            currentYOffset=CombatPositionNavigation.CurrentYOffset, status1823=ownBuff,status1824=partnerBuff,
            actionStatus=status,rangeOrSightStatus=rangeOrSight
        });
        return response;
    }
}
