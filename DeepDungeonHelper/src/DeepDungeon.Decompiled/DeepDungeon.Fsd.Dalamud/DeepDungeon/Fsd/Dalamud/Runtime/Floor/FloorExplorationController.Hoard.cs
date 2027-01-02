#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    private HoardField? _hoardField;

    internal static bool OwnsHoard(FarmingPlan? plan) => plan is
        { Mode:FarmingMode.Hoard,TeamMember:false,DungeonId:>=1 and <=4,ReusesSave:false } &&
        (!plan.FixedParty.Enabled || plan.FixedParty.Role==FixedPartyRole.Leader);

    internal bool IsolatingHoardMob => _coordPipeline?.ActiveChestOp?.Isolating==true;

    internal void BeginHoardFrame()
    {
        if (_hoardField!=null) _hoardField.Renewed=false;
    }

    internal void EndHoardFrame()
    {
        // An early return (lost observations, emergency dodge, party revive)
        // must not strand the character at a temporary attack height.
        if (_hoardField is not { Renewed:false } field || (!field.Held && !IsolatingHoardMob)) return;
        _coordPipeline?.ActiveChestOp?.RevokeHoardPull();
        field.Release();
        if (_ctx.HasHoardBlocker) _ctx.ClearingTargetId=null;
        if (_ctx.CombatAssist.TargetingHoardBlocker) _ctx.CombatAssist.Suspend();
    }

    private HoardOpportunity ProbeDeferred(HoardChestRetryEntry entry,FloorObjectEvidenceSnapshot evidence,Vector3 player)
    {
        if (IsDisposed || _ctx.Revival.Active || _ctx.Rescue.Active || !OwnsHoard(_ctx.FarmingPlan) ||
            _ctx.Duty.IsTransitioning || _ctx.Duty.StateReadFailed || _ctx.Manual.Active ||
            _ctx.Knowledge.Floor?.HoardAcquired!=false ||
            !evidence.Available || _navigation==null || IsRescueUnsafe || _hoardField==null ||
            CombatTargetingHelpers.CombatActive()) return default;
        // Unloading a room proves nothing. A single distant recheck is
        // allowed only after completing other work on the same floor.
        bool distant=HoardAccess.Distance2(player,entry.Position)>24*24;
        foreach(var c in evidence.Chests)
        {
            if (c.Kind!=FloorChestKind.Banded || Vector3.DistanceSquared(c.Object.Position,entry.Position)>.25f) continue;
            if (entry.EntityId!=c.Object.EntityId || !c.Object.IsTargetable) return default;
            var pos=c.Object.Position;
            if (HoardAccess.Distance2(player,pos)<=4 &&
                CombatPositionNavigation.SampleSight(player,pos).Clear) return new(Direct:true);
            if (distant) return new(Distant:true);
            if (!_hoardField.Observe(player,pos,0)) return default;
            int count=0;
            bool eligible=false;
            foreach (var mob in _hoardField.Enemies)
            {
                if(!mob.Blocks) continue;
                ++count;
                eligible|=mob.Eligible;
            }
            if(HoardAccess.ProtectedArea(_hoardField.Enemies,player,pos))return default;
            return new(Clear:count==0, Blockers:count,Isolated:eligible && count==1);
        }
        return new(Distant:distant);
    }

    private sealed class HoardField(FloorExplorationController floor) : IHoardField
    {
        public List<HoardThreat> Enemies {get;}=new(16);
        public float Range {get;private set;}
        public float Height=>CombatPositionNavigation.ObservedOffset;
        private bool _held;
        internal bool Renewed;
        internal bool Held=>_held;

        public unsafe bool Observe(Vector3 player,Vector3 chest,ulong locked)
        {
            Enemies.Clear();
            var ctx=floor._ctx;
            var dd=floor._scopeDd;
            if (dd==null || floor.IsDisposed || floor.Kind!=FloorRuntimeKind.Normal ||
                !OwnsHoard(ctx.FarmingPlan) || ctx.FarmingPlan!.DungeonId!=floor.DungeonId ||
                !ctx.EntryReadyForDuty || !ctx.Duty.IsInDuty || ctx.Duty.IsBossFloor ||
                ctx.Duty.Floor!=floor.Floor || ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed ||
                ctx.StatusIsError || ctx.DutyCompletionObserved || ctx.DutyFailureObserved ||
                ctx.AttemptAborted || ctx.Token.IsCancellationRequested || ctx.Manual.Active ||
                ctx.Rescue.Active || ctx.Revival.Active || ctx.Knowledge.Floor?.HoardAcquired!=false ||
                !ctx.Configuration.FlexibleDynamicOffsetEnabled || DutyState.IsClientTransitioning ||
                floor.ObjectEvidence.Current is not { Available:true } || floor._navBitmap==null ||
                floor._navigation==null || floor.IsRescueUnsafe || FixedPartyRuntimeBridge.BlocksFloorExploration ||
                ctx.Encounters is EncounterMechanicHost {GazeTurn:not null} ||
                FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.CombatRaiseLease) ||
                FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.ChestRaiseLease)!=_held ||
                FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.SelfDeathLease) ||
                FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.PartyRaiseLease) ||
                Service.GameObjects==null || CombatTargetingHelpers.CombatActive() ||
                Service.LocalPlayer is not {IsDead:false, MaxHp:>0} pc ||
                (long)pc.CurrentHp*100<75L*pc.MaxHp ||
                !float.IsFinite(player.LengthSquared()+chest.LengthSquared()+Height)) return false;

            var plan=ctx.FarmingPlan;
            var party=Service.PartyList;
            if (plan.IsTeam)
            {
                int leader=(int)party.PartyLeaderIndex;
                if (!PartyPresence.Alive(plan.MemberCount+1) || leader<0 || leader>=party.Length ||
                    (ulong)(party[leader]?.ContentId??0)!=(ulong)Service.PlayerState.ContentId) return false;
                if (locked==0 && (!TeamRoster.TryRead(plan.Mode,plan.FixedParty.Role,out var roster,out _) ||
                    roster.Key!=plan.TeamRoster)) return false;
            }
            else if(party.Length>1) return false;

            var now=DateTime.UtcNow;
            var pending=floor.Pulls.Pending(now);
            if(pending!=0 && pending!=locked) return false;
            foreach (var status in pc.StatusList)
                if (RevivalWindow.Weakness(status.StatusId) ||
                    CombatPositionRecoveryController.IsTemporaryActionLock(status.StatusId,status.RemainingTime)) return false;

            Range=ctx.CombatAssist.GetEngageRange();
            if (!float.IsFinite(Range) || Range<=0) return false;
            int room=floor.RoomIndexOf(dd,player)??-1, goal=floor.RoomIndexOf(dd,chest)??-1;
            foreach (var obj in Service.GameObjects)
            {
                if(obj is not IBattleNpc {SubKind:5, IsDead:false,CurrentHp:>0} mob) continue;
                var pos=mob.Position;
                if(!float.IsFinite(pos.LengthSquared())) return false;
                float d=HoardAccess.Distance2(pos,chest);
                if (d>44*44 && mob.GameObjectId!=locked) continue;
                bool mimic=PriorityAggroTargeting.IsMimic(mob.NameId);
                bool danger=mob.NameId==0 || !mob.IsTargetable ||
                    PriorityAggroTargeting.PullRisk(ctx,mob.NameId)!=AggroThreat.Normal ||
                    mimic || ctx.IsPullExcluded(mob) ||
                    !MobPullPolicy.CanInitiate(ctx.FarmingPlan.Mode,floor.DungeonId,floor.Floor,mob.NameId,mob.Name.TextValue) ||
                    CombatTargetingHelpers.IsFighting(mob);
                bool blocks=d<=HoardAccess.MaxExcursion*HoardAccess.MaxExcursion &&
                    FlexibleDynamicOffsetPolicy.ThreatensChest(player,room,chest,goal,
                        new HostilePresence(pos,floor.RoomIndexOf(dd,pos)??-1));
                bool ok=blocks && !danger && ctx.CanClearHoardBlocker(mob) &&
                    floor._coordRecoveryController?.IsPullTargetUnavailable(mob.GameObjectId,pos,now)!=true;
                Enemies.Add(new(mob.GameObjectId,pos,mob.CurrentHp,blocks,ok,danger,mimic));
            }
            Renewed=true;
            return true;
        }

        public bool Ground(Vector3 player,Vector3 seed,out Vector3 point)
        {
            point=default;
            var map=floor._navBitmap;
            if(map==null || CombatPositionNavigation.BitmapGroundPoint(map,seed) is not { } p ||
                !map.CanStand(p) || !map.CanTraverse(player,p) ||
                !HoardAccess.TrapFree(floor.ObjectEvidence.Current,player,p)) return false;
            point=p;
            return true;
        }

        public bool Clear(Vector3 point,Vector3 target,float height) =>
            CombatPositionNavigation.CheckAttack(point,target,Range,height,.35f,.08f).Allowed;

        public bool CastingOn(ulong target) => Service.LocalPlayer is { IsCasting:true } pc &&
            pc.CastTargetObjectId==target && Service.TargetManager.Target?.GameObjectId==target;

        public bool Lift(float height)
        {
            if (_held || !float.IsFinite(height) || height>0 || height<=Height ||
                Service.Condition[ConditionFlag.Casting] || Service.LocalPlayer?.IsCasting!=false ||
                FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.ChestRaiseLease)) return false;
            _held=true;
            try { FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.ChestRaiseLease,height); }
            catch { Release(); throw; }
            return true;
        }

        public void Release()
        {
            if (!_held) return;
            _held=false;
            FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.ChestRaiseLease);
        }
    }
}
