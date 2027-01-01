#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

internal sealed partial class FarmingScenario
{
    private readonly TargetHoardMeter _sacks=new();
    private IReadOnlyList<SaveSlotSnapshot>? _memberBefore;
    private TeamLobby? _receipts;
    private bool _settlementVerified;
    private SaveSlotSnapshot[]? _preparedMemberRows;
    private long? _bagWait;
    internal bool Directed => Session.Plan.Target!=null;
    internal bool MetQuantity => Directed && Session.ReachedSacks;
    private int EntranceMask => !Directed || Session.OwnedSlot>=0 ? 0 :
        _team?.SharedMask ?? Session.Plan.TargetBand!.EntryMask;

    private string DirectedName()
    {
        var band=Session.Plan.TargetBand!;
        return Session.PlanConfirmed
            ? L10n.Text($"定向挖宝 · {band.Zh} · 实收 {Session.SacksReceived}",$"Target hoard · {band.En} · {Session.SacksReceived} received")
            : L10n.Text("定向挖宝 · 等待队长","Target hoard · awaiting leader");
    }

    private bool StopTarget(RunContext ctx,string why)
    {
        _complete=ctx.StatusIsError=true;
        ctx.StatusLine=why+L10n.Text(" 已停止，保留存档。"," Stopped. Save preserved.");
        ctx.RecordDiagnostic?.Invoke("target-hoard-stop",new {reason=why,entry=_entryFloor,
            item=Session.Plan.Target?.Item,received=Session.SacksReceived});
        return false;
    }

    // Bind the baseline before entering. Results are read only after a
    // confirmed clear, with the character back outside the dungeon.
    private bool PrepareTarget(RunContext ctx)
    {
        if (!Directed) return true;
        if (!Session.PlanConfirmed || Session.Plan.TargetBand is not { } band ||
            !band.ValidSet(Session.NextFloor) || Session.OwnedSlot<0 && EntranceMask==0)
            return StopTarget(ctx,L10n.Text("无法确认目标宝藏或共同入口。","Unable to verify the target or common entrance."));
        if (_sacks.Before.HasValue) return true;
        if (ctx.Duty.IsInDuty) return StopTarget(ctx,L10n.Text("入本前缺少背包记录。","No pre-entry inventory snapshot."));
        if (!Session.CheckOwner(CreatedSaveProof.Current()))
            return StopTarget(ctx,L10n.Text("角色或职业已变更。","Character or job changed."));
        if (!_sacks.Bind(band.Item,DeepDungeonLootTracker.LoadedRewardCount(band.Item)))
        {
            _bagWait??=Environment.TickCount64;
            if (Environment.TickCount64-_bagWait>20000)
                return StopTarget(ctx,L10n.Text("无法读取目标宝藏库存。","Target bag inventory unavailable."));
            ctx.StatusLine=L10n.Text("等待背包加载。","Waiting for inventory.");
            return false;
        }
        ctx.RecordDiagnostic?.Invoke("target-hoard-start",new { item=band.Item, before=_sacks.Before,
            allowed=EntranceMask, floor=Session.NextFloor, slot=Session.OwnedSlot,
            quantity=Session.Plan.Target!.Quantity, received=Session.SacksReceived });
        return true;
    }

    private void ApplyTargetSet(RunContext ctx,int entry)
    {
        var speed=ctx.Configuration.Farming.GetPreferences(ctx.Configuration,FarmingMode.SpeedLeveling);
        var plan=Session.Plan.ForSet(entry,new(false,speed.OpenGold,speed.OpenSilver,speed.OpenBronze));
        ctx.FarmingPlan=plan;
        ctx.RunOptions.Update(o=>
        {
            o.BandedEnabled=plan.BandedEnabled;
            o.OpenGold=plan.OpenGold;
            o.OpenSilver=plan.OpenSilver;
            o.OpenBronze=plan.OpenBronze;
            o.HarvestChestsRequired=plan.Mode==FarmingMode.Hoard && plan.TeamMember;
            o.DiscoveryOnly=false;
        });
        ctx.RecordDiagnostic?.Invoke("target-hoard-set",new { entry, item=plan.Target!.Item,
            stage=plan.Mode.ToString(), leader=!plan.TeamMember, slot=Session.OwnedSlot,
            modeKey=StrategyBook.ModeKey(plan.Mode,plan.FixedParty.Enabled,false) });
    }

    private bool ContinueMember(RunContext ctx,IReadOnlyList<SaveSlotSnapshot> rows)
    {
        if (_preparedMemberRows!=null)
            return _preparedMemberRows.SequenceEqual(rows) ||
                StopTarget(ctx,L10n.Text("重新集合时队员存档有变化。","The member save changed during regrouping."));
        var ticket=CreatedSaveProof.Get(Session);
        if (ticket==null || !ticket.Continue(Session.NextFloor,rows,CreatedSaveProof.Current(),true))
            return StopTarget(ctx,L10n.Text("无法核对队员的续跑存档。","Member save no longer matches."));
        _preparedMemberRows=rows.ToArray();
        return true;
    }

    private bool BindMemberReceipt(RunContext ctx,IReadOnlyList<SaveSlotSnapshot> rows,int next,bool deleting)
    {
        var owner=CreatedSaveProof.Current();
        if (_memberBefore==null || owner!=Session.Owner || _memberConfirm?.ConfirmedFloor!=_entryFloor)
            return StopTarget(ctx,L10n.Text("缺少队员新建存档的凭据。","Missing member save evidence."));
        var receipt=CreatedSaveProof.ForTarget(Session.Plan.DungeonId,Session.OwnedSlot,_entryFloor,
            owner.Actor,owner.Job,_memberBefore,true,SaveEventCompat.Strict);
        if (receipt==null || !receipt.ConfirmDuty(Session.Plan.DungeonId,_entryFloor,owner,true) ||
            !receipt.CanSelect(Session.Plan.DungeonId,Session.OwnedSlot,rows,owner) ||
            (!deleting && !receipt.Continue(next,rows,owner,false)))
            return StopTarget(ctx,L10n.Text("队员存档归属不一致。","Member save ownership changed."));
        CreatedSaveProof.Remember(Session,receipt);
        return true;
    }

    // This barrier runs before opening any reset window. A missing peer, a
    // different count or a different segment cannot authorize cleanup.
    private bool SettleTarget(RunContext ctx,FarmingSessionDecision decision)
    {
        if (_settlementVerified) return true;
        if (ctx.DutyFailureObserved)
            return StopTarget(ctx,L10n.Text($"第 {_entryFloor}–{_entryFloor+9} 层攻略失败。定向挖宝已停止，保留存档。",
                $"Floors {_entryFloor}–{_entryFloor+9} failed. Target hoard stopped. Save preserved."));
        if (decision.Error.Length!=0 || ctx.Duty.IsInDuty ||
            ctx.AttemptAborted || !ctx.DutyCompletionObserved ||
            _entryFloor+9==Session.Plan.MaxFloor && !ctx.TerminalRewardVerified)
            return StopTarget(ctx,L10n.Text("未能核实本组通关或终局奖励。","Set completion or summit reward unverified."));
        if (Session.Owner!=CreatedSaveProof.Current())
            return StopTarget(ctx,L10n.Text("结算时角色或职业不符。","Character or job changed at settlement."));
        var band=Session.Plan.TargetBand!;
        if (band.Collects(_entryFloor) && _sacks.Delta==null)
        {
            var check=_sacks.Sample(band.Item,DeepDungeonLootTracker.LoadedRewardCount(band.Item),Environment.TickCount64);
            if (check==SackCheck.Pending)
            {
                ctx.StatusLine=L10n.Text("正在核对本组目标宝藏的实际增加量。","Checking this set’s sack inventory increase.");
                return false;
            }
            if (check!=SackCheck.Confirmed || !Session.Credit(_entryFloor,_sacks))
            {
                RecordReceipt(ctx,"uncertain");
                return StopTarget(ctx,L10n.Text("目标宝藏到账数量未确认。","Sack inventory increase could not be verified."));
            }
            RecordReceipt(ctx,"confirmed");
        }
        if (Session.Plan.IsTeam)
        {
            _receipts??=new TeamLobby(Session.Plan,_entryFloor,ctx,"receipts",new TargetHoardParty(Session,true));
            _receipts.MemberVerified();
            if (!_receipts.Update(ctx)) return false;
            ctx.RecordDiagnostic?.Invoke("target-hoard-group-verified",new { entry=_entryFloor,
                item=band.Item, total=Session.SacksReceived, partySize=Session.Plan.MemberCount+1 });
            _receipts.Dispose();
            _receipts=null;
        }
        _settlementVerified=true;
        return true;
    }

    private void RecordReceipt(RunContext ctx,string outcome) => ctx.RecordDiagnostic?.Invoke("target-hoard-receipt",
        new { outcome, item=_sacks.Item, entry=_entryFloor,before=_sacks.Before,after=_sacks.After,
            observed=_sacks.Observed,delta=_sacks.Delta,total=Session.SacksReceived,goal=Session.Plan.Target!.Quantity });

    private bool CanConfirmTargetReset()
    {
        var plan=Session.Plan;
        return _settlementVerified && Session.Owner==CreatedSaveProof.Current() &&
            (!plan.IsTeam || TeamRoster.TryRead(plan.Mode,plan.FixedParty.Role,out var party,out _) &&
                party.Key==plan.TeamRoster && party.Count==plan.MemberCount && party.Index==plan.MemberIndex);
    }


    private bool PinTargetPause(RunContext ctx,int next,IReadOnlyList<SaveSlotSnapshot>? justBound)
    {
        var proof=CreatedSaveProof.Get(Session);
        if (Session.Owner!=CreatedSaveProof.Current() || proof==null)
            return StopTarget(ctx,L10n.Text("暂停前无法核实本轮存档。","Cannot confirm this save before pausing."));
        if (Session.Plan.TeamMember)
        {
            if (justBound==null && !_manualSaveOpener.InspectMember(ctx,_dungeon,Session,MemberRead.Pause,
                _entryFloor,next,out justBound)) return false;
            if (!proof.Continue(next,justBound,Session.Owner,false) ||
                !Session.PrepareSource(next).Observe(justBound,out _,out _))
                return StopTarget(ctx,L10n.Text("队员暂停存档有变化。","Member save changed before pausing."));
        }
        else
        {
            _verification??=new DungeonEntryController(_dungeon,next,0,Session.PrepareSource(next),verifyOnly:true) {Proof=proof};
            if (!_verification.IsPrepared) _verification.Prepare(ctx);
            var result=_verification.Update();
            if (result.Outcome==EntryOutcome.Pending) return false;
            if (result.Outcome!=EntryOutcome.SourceVerified)
                return StopTarget(ctx,L10n.Text("暂停前无法核实下一层段。","Next set not confirmed before pause."));
        }
        if (Session.Source.Pinned is not { } row || row.Index!=Session.OwnedSlot ||
            row.StartFloor!=next || !row.Enterable || row.Empty || string.IsNullOrWhiteSpace(row.RowFingerprint))
            return StopTarget(ctx,L10n.Text("暂停存档信息不完整。","Incomplete pause receipt."));
        Session.Source.PinCheckpoint(row);
        ctx.RecordDiagnostic?.Invoke("target-hoard-paused",new { next,slot=row.Index,received=Session.SacksReceived });
        return true;
    }

}
