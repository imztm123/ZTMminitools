#nullable enable
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed partial class FloorExplorationController
{
    private bool _returnControl;
    private ulong _returnId;
    private Vector3? _returnPosition;
    private long _nextReturnSearch,_nextReturnClick,_sentReturnAt;
    private int _visitedReturnRooms;
    private long _nextScoutAt;
    private Vector3? _scout;
    private int _scoutRoom=-1;

    private static float ReturnDistanceSq(Vector3 a,Vector3 b) =>
        (a.X-b.X)*(a.X-b.X)+(a.Z-b.Z)*(a.Z-b.Z);

    private static bool NearbyThreat(IBattleNpc mob,Vector3 player,Vector3 device) =>
        PartyReturnPolicy.NeedsClearing(Math.Min(ReturnDistanceSq(mob.Position,player),
            ReturnDistanceSq(mob.Position,device)),PriorityAggroTargeting.IsMimic(mob.NameId));

    internal static bool ClearForGround(Vector3 player,Vector3 target)
    {
        foreach (var obj in Service.GameObjects)
            if (obj is IBattleNpc { SubKind:5, IsDead:false, CurrentHp:>0 } mob &&
                NearbyThreat(mob,player,target)) return false;
        return true;
    }

    private unsafe Vector3? FindReturnRoom(InstanceContentDeepDungeon* dd,Vector3 player,long now,bool seekEnemy=false)
    {
        if (seekEnemy && now<_nextScoutAt) return _scout;
        if (!seekEnemy && now<_nextReturnSearch) return _returnPosition;
        if (seekEnemy) _nextScoutAt=now+750;
        else _nextReturnSearch=now+750;
        var rooms=RoomGraph.BuildReachableRoomOrder(dd,RoomGraph.GetLocalPlayerRoomIndex(dd));
        Vector3? explore=null;
        foreach (int room in rooms)
        {
            if (room is <0 or >=25 || !MapPos.TryGetRoomCenter(dd,room,out var pos)) continue;
            var flags=dd->MapData[room];
            if (!seekEnemy && (flags&InstanceContentDeepDungeon.RoomFlags.Return)!=0) return pos;
            if (ReturnDistanceSq(pos,player)<16) _visitedReturnRooms|=1<<room;
            if (!explore.HasValue && (_visitedReturnRooms & (1<<room))==0 &&
                (flags&InstanceContentDeepDungeon.RoomFlags.Passage)==0)
            {
                explore=pos;
                _scoutRoom=room;
            }
        }
        if (!explore.HasValue) _visitedReturnRooms=0;
        return explore;
    }

    private void StopReturnMotion()
    {
        _ctx?.Rescue.Yield();
        if (!_returnControl) return;
        _returnControl=false;
        if (_ctx!=null) _ctx.ClearingTargetId=null;
        _navigation?.Cancel();
    }

    // This runs before the passage/chest arbiter, but after gaze and high-risk
    // avoidance. Only the current operator has a movement or proactive pull.
    internal unsafe bool TryPartyReturn(InstanceContentDeepDungeon* dd)
    {
        if (_ctx==null || Kind!=FloorRuntimeKind.Normal) return false;
        var rescue=_ctx.Rescue;
        if (!rescue.Active || FixedPartyRuntimeBridge.BlocksFloorExploration ||
            Service.LocalPlayer is not { IsDead:false } local || _ctx.Duty.IsTransitioning ||
            _ctx.Duty.StateReadFailed || _ctx.DutyFailureObserved || _ctx.DutyCompletionObserved ||
            _ctx.StatusIsError || _ctx.Token.IsCancellationRequested || _ctx.FarmingPlan==null)
        {
            if (_returnControl || rescue.HasLease) StopReturnMotion();
            return false;
        }
        EnsureCoordScope(dd);
        if (_navigation==null || _navigation.NeedsSafetyPlan || CombatTargetingHelpers.CombatActive() ||
            MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked ||
            _ctx.Encounters is EncounterMechanicHost { GazeTurn:not null } ||
            _ctx.Encounters is EncounterMechanicHost { WaitingForSerenity:true })
        {
            StopReturnMotion();
            return false;
        }
        if (!_returnControl)
        {
            _ctx.CombatAssist.Suspend();
            _navigation.Cancel();
            _ctx.ClearingTargetId=null;
            _returnControl=true;
            _floorNoProgressWatchdog.Reset();
            Pulls.Observe(null,FloorObjectiveKind.None,null,DateTime.UtcNow);
        }
        _normalActivity=new FloorActivity(_ctx.Duty.PassageOpen,false);
        rescue.Operating=true;
        long now=Environment.TickCount64;
        RescueRoom=RoomGraph.GetLocalPlayerRoomIndex(dd);
        if (!rescue.Mine)
            return ReturnWait("standby",L10n.Text("队友倒地，等待救援或复活确认。","Waiting for party revival."),now);

        var player=local.Position;
        uint desired=PartyReturnPolicy.ObjectId(DungeonId);
        IGameObject? device=null;
        foreach (var obj in Service.GameObjects)
        {
            if (obj.ObjectKind!=ObjectKind.EventObj || obj.BaseId!=desired || obj.GameObjectId==0) continue;
            if (device!=null && device.GameObjectId!=obj.GameObjectId)
                return ReturnWait("multiple",L10n.Text("等待确认再生装置。","Checking the return device."),now);
            device=obj;
        }
        if (device!=null)
        {
            if (device.GameObjectId!=_returnId) rescue.GroundOff();
            _returnId=device.GameObjectId;
            _returnPosition=device.Position;
        }
        else
        {
            rescue.GroundOff();
            _returnPosition=FindReturnRoom(dd,player,now);
        }
        var pos=_returnPosition ?? player;
        bool charged=dd->ReturnProgress>=11;
        if (rescue.Waiting(now))
        {
            bool keep=(now-_sentReturnAt<2500 || local.IsCasting || Service.Condition[ConditionFlag.OccupiedInEvent]) &&
                device!=null && ClearForGround(player,pos);
            return ReturnWait("verify",L10n.Text("已操作再生装置，等待队友复活。","Waiting for the return device to raise the party."),now,keep);
        }
        if (local.IsCasting || Service.Condition[ConditionFlag.Casting] ||
            Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent] ||
            Service.Condition[ConditionFlag.Occupied33] || DeepDungeonUi.IsAddonVisible("SelectYesno"))
            return ReturnWait("busy",L10n.Text("等待交互完成。","Waiting for interaction."),now);

        IBattleNpc? best=null;
        float cost=float.PositiveInfinity;
        bool unsafeToRise=false;
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleNpc { SubKind:5, IsDead:false, CurrentHp:>0 } mob) continue;
            bool near=device!=null && NearbyThreat(mob,
                ReturnDistanceSq(player,pos)<=36 ? player : pos,pos);
            unsafeToRise|=near;
            if (_ctx.PartyRecovery || (!near && charged) || !mob.IsTargetable || _ctx.IsPullExcluded(mob) ||
                !MobPullPolicy.QuotaEligible(DungeonId,mob.NameId) || _ctx.IsCombatTargetSuppressed(mob.GameObjectId) ||
                _ctx.CoolingNewPull(mob) || _coordRecoveryController?.IsPullTargetUnavailable(mob.GameObjectId,mob.Position,DateTime.UtcNow)==true)
                continue;
            // Threats at the return device take priority over ordinary quota kills.
            float score=PartyReturnPolicy.Cost(near,ReturnDistanceSq(mob.Position,pos),ReturnDistanceSq(mob.Position,player),
                mob.GameObjectId==rescue.Target);
            if (score<cost) { best=mob; cost=score; }
        }
        if (PartyReturnPolicy.WaitForRecovery(_ctx.PartyRecovery,charged,unsafeToRise))
            return ReturnWait("weakness", L10n.Text("衰弱保护中，暂不主动清怪。等待安全救援。",
                "Weakened. Waiting for a safe rescue without pulling."),now);
        if (best!=null)
        {
            if (rescue.HasLease)
                return ReturnWait("danger-returned",L10n.Text("附近有敌人靠近，已中止上浮。","An enemy approached. Cancelling the return interaction."),now);
            if (rescue.Target!=best.GameObjectId && Pulls.Pending(DateTime.UtcNow)!=0)
                return ReturnWait("pending-pull",L10n.Text("等待救援目标进战。","Waiting for the rescue pull."),now);
            rescue.Target=best.GameObjectId;
            _ctx.ClearingTargetId=rescue.Target;
            var result=NavigateToAttack(new AttackTargetVerb(rescue.Target,best.Position){IsProactivePull=true});
            _status=_ctx.StatusLine=unsafeToRise ? L10n.Text("正在清理再生装置周围的敌人。","Clearing the return device area.") :
                L10n.Text("队友倒地，继续清怪点亮再生装置。","Defeating enemies to activate the return device.");
            rescue.Report(_ctx,unsafeToRise?"clear-area":"charge",now,new { best.NameId,charged,
                progress=(int)dd->ReturnProgress,nav=result.ToString() });
            return true;
        }
        rescue.Target=0;
        _ctx.ClearingTargetId=null;
        if (unsafeToRise || Pulls.Pending(DateTime.UtcNow)!=0)
            return ReturnWait("unsafe",L10n.Text("再生装置附近有威胁，暂不上浮。","Unsafe to surface near the return device."),now);
        if (!charged)
        {
            // A lit passage may have stopped the quota search. Continue exploring
            // reachable rooms if no eligible charge target is loaded.
            rescue.GroundOff();
            _scout=FindReturnRoom(dd,player,now,true);
            if (_scout is { } next)
            {
                var state=_navigation.Navigate(next,player,2.5f);
                if (state is NavigationState.Failed or NavigationState.StuckGiveUp or NavigationState.Arrived)
                {
                    if (_scoutRoom>=0) _visitedReturnRooms|=1<<_scoutRoom;
                    _scout=null;
                }
                _status=_ctx.StatusLine=L10n.Text("寻找可击败的敌人，点亮再生装置。","Looking for enemies to charge the return device.");
                rescue.Report(_ctx,"find-enemies",now,new {room=_scoutRoom,progress=(int)dd->ReturnProgress});
                return true;
            }
        }
        if (!_returnPosition.HasValue)
            return ReturnWait("search",L10n.Text("正在寻找再生装置。","Looking for the return device."),now);

        float distance=MathF.Sqrt(ReturnDistanceSq(player,pos));
        if (device!=null) _ctx.Manual.Watch.Approach(now,device.GameObjectId,distance);
        float height=MathF.Abs(player.Y-pos.Y);
        float offset=CombatPositionNavigation.ObservedOffset;
        if (device==null || !PartyReturnPolicy.InApproach(distance,player.Y-pos.Y,offset))
        {
            rescue.GroundOff();
            var nav=_navigation.Navigate(pos,player,device==null ? 2f : 1.6f);
            if (nav is NavigationState.Failed or NavigationState.StuckGiveUp)
                return ReturnWait("no-route",L10n.Text("再生装置暂时不可达，正在重新选路。","Rechecking the route to the return device."),now);
            _status=_ctx.StatusLine=L10n.Text("前往再生装置。","Approaching the return device.");
            rescue.Report(_ctx,"approach",now,new { loaded=device!=null,charged,distance,height,nav=nav.ToString() });
            return true;
        }
        if (!charged || !device.IsTargetable || !rescue.CanUse(now) || now<_nextReturnClick)
            return ReturnWait("not-ready",L10n.Text("等待再生装置就绪。","Waiting for the return device."),now);
        _navigation.Cancel();
        long settled=rescue.EnsureGround(now,offset);
        if (settled<0)
        {
            _nextReturnClick=now+5000;
            return ReturnWait("height-unverified",L10n.Text("未能确认已回到地面，暂缓使用再生装置。",
                "Ground height unconfirmed. Return device interaction deferred."),now);
        }
        _status=_ctx.StatusLine=L10n.Text("等待回到地面，准备复活队友。","Waiting at ground level to revive the party.");
        rescue.Report(_ctx,"ground",now,new { offset=float.IsFinite(offset)?(float?)offset:null,settled });
        if (!PartyReturnPolicy.CanTouch(rescue.CanUse(now),charged,device.IsTargetable,false,distance,height,offset,settled))
            return true;

        // Recheck election, death, threats and the actual offset after the
        // height change. Never interact by proximity, map flag or name alone.
        rescue.Observe(_ctx,_ctx.FarmingPlan,local,now,true);
        var current=Service.GameObjects.SearchById(_returnId);
        if (current==null || current.BaseId!=desired || current.ObjectKind!=ObjectKind.EventObj ||
            !rescue.HasLease || !PartyReturnPolicy.CanTouch(rescue.CanUse(now),dd->ReturnProgress>=11,current.IsTargetable,
                CombatTargetingHelpers.CombatActive() || !ClearForGround(local.Position,current.Position),
                MathF.Sqrt(ReturnDistanceSq(local.Position,current.Position)),MathF.Abs(local.Position.Y-current.Position.Y),
                CombatPositionNavigation.ObservedOffset,settled))
        {
            rescue.GroundOff();
            return true;
        }
        _nextReturnClick=now+2000;
        GameInteraction.InteractWith(current,3f,force:false,out var failure,out var sent);
        rescue.Sent(now);
        if (sent) { _sentReturnAt=now; _ctx.Manual.Watch.Dispatched(now); }
        else rescue.GroundOff();
        rescue.Report(_ctx,"interact",now,new { desired,offset,sent,failure });
        return true;
    }

    private bool ReturnWait(string stage,string status,long now,bool keepGround=false)
    {
        _navigation?.Cancel();
        _ctx!.ClearingTargetId=null;
        _ctx.Rescue.Target=0;
        if (!keepGround) _ctx.Rescue.GroundOff();
        _status=_ctx.StatusLine=status;
        _ctx.Rescue.Report(_ctx,stage,now);
        return true;
    }
}
