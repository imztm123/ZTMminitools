#nullable enable
using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct ReviveOffer(int Instance,ushort Window,int Template,string Question,bool Ready);

internal sealed class ReviveGate
{
    private ReviveOffer _last;
    private int _attempts,_total;
    private long _since,_lastDispatch,_missing=-1;

    internal void Reset()
    {
        _last=default;
        _attempts=_total=0;
        _since=_lastDispatch=0;
        _missing=-1;
    }

    internal static bool Eligible(bool fixedParty,int members,bool inDungeon,bool dead,bool manual,
        bool transitioning,bool ended) => fixedParty && members is >=2 and <=4 && inDungeon && dead &&
        !manual && !transitioning && !ended;

    // A successful callback only means it was delivered. Life is confirmed
    // separately by the client's next living-player observation.
    internal int Prepare(long now,ReviveOffer? candidate)
    {
        if (!candidate.HasValue)
        {
            if (_missing<0) _missing=now;
            if (now-_missing>=1000) { _last=default; _attempts=0; }
            _since=now;
            return 0;
        }
        _missing=-1;
        var offer=candidate.Value;
        if (!offer.Ready || offer.Template==0 || string.IsNullOrEmpty(offer.Question))
        {
            _since=now;
            return 0;
        }
        if (offer!=_last)
        {
            _last=offer;
            _attempts=0;
            _since=now;
            return 0;
        }
        if (_attempts>=2 || _total>=4 || now-_since<120 || _total>0 && now-_lastDispatch<3000) return 0;
        return _attempts+1;
    }

    internal void Sent(long now) { ++_attempts; ++_total; _lastDispatch=now; }
}

internal sealed unsafe class PartyReviveConsent
{
    private readonly ReviveGate _gate=new();
    private readonly string[] _rows=new string[3];
    private long _poll,_nextLog;
    private bool _inDeath,_loaded;
    private string _stage="";
    private int _sent;
    private uint _actor;
    private int _floor;

    internal void Reset()
    {
        _gate.Reset();
        Array.Clear(_offers);
        _inDeath=false;
        _sent=0;
        _actor=0;
        _floor=0;
        _stage="";
        _poll=_nextLog=0;
    }

    internal void Living(RunContext context)
    {
        if (!_inDeath) return;
        Record(context,_sent>0?"alive":"alive-without-click",Environment.TickCount64);
        Reset();
    }

    private void Record(RunContext context,string stage,long now,ReviveOffer offer=default)
    {
        if (stage==_stage && now<_nextLog) return;
        _stage=stage;
        _nextLog=now+15000;
        context.RecordDiagnostic?.Invoke("party-revive-consent",new {stage,area=context.Duty.DungeonId,
            floor=context.Duty.Floor,instance=offer.Instance,window=offer.Window,row=offer.Template,
            enabled=offer.Ready,attempts=_sent});
    }

    private static bool Eligible(RunContext ctx,IPlayerCharacter player) =>
        ReviveGate.Eligible(ctx.FarmingPlan?.FixedParty.Enabled==true,Service.PartyList.Length,
            ctx.EntryReadyForDuty && ctx.Duty.IsInDuty && ctx.Duty.DungeonId is >=1 and <=4 &&
            ctx.FarmingPlan?.DungeonId==ctx.Duty.DungeonId &&
            ManualIdentity.Eligible(ctx.Duty.DungeonId,ctx.Duty.Floor),
            player.IsDead,ctx.Manual.Active,ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed ||
            DutyState.IsClientTransitioning,ctx.StatusIsError || ctx.DutyFailureObserved || ctx.DutyCompletionObserved ||
            ctx.AttemptAborted || ctx.Token.IsCancellationRequested);

    private static bool SameParty(FarmingPlan plan)
    {
        if (!TeamRoster.TryRead(plan.Mode,plan.FixedParty.Role,out var team,out _,allowUnloadedJobs:true)) return false;
        return !plan.IsTeam || team.Key==plan.TeamRoster;
    }

    private void LoadRows()
    {
        if (_loaded) return;
        var addon=Service.DataManager.GetExcelSheet<Addon>();
        _rows[0]=ExitWindowText.Clean(addon.GetRowOrDefault(112)?.Text.ToString());
        _rows[1]=ExitWindowText.Clean(addon.GetRowOrDefault(113)?.Text.ToString());
        _rows[2]=ExitWindowText.Clean(addon.GetRowOrDefault(3787)?.Text.ToString());
        _loaded=_rows[0].Length>0 && _rows[1].Length>0 && _rows[2].Length>0;
    }

    internal static int Named(string question,string who,string world,string rebirth,string raise)
    {
        if (string.IsNullOrEmpty(who) || question.Length>512) return 0;
        int index=question.IndexOf(who,StringComparison.Ordinal);
        if (index<0) return 0;
        int length=who.Length;
        var suffix=question.AsSpan(index+length);
        if (suffix.Length>0 && (suffix[0]=='@' || suffix[0]=='\ue05d') &&
            world.Length>0 && suffix[1..].StartsWith(world,StringComparison.Ordinal)) length+=1+world.Length;
        string stripped=question.Remove(index,length);
        if (stripped.Length==0) return 0;
        return stripped==rebirth ? 113 : stripped==raise ? 3787 : 0;
    }

    private int Match(string text)
    {
        if(string.IsNullOrWhiteSpace(text) || text.Length>512) return 0;
        string prompt=ExitWindowText.Clean(text);
        if (prompt.Length==0) return 0;
        LoadRows();
        if (prompt==_rows[0] || FixedPartyRevivePromptPolicy.ShouldConfirm(text)) return 112;
        var party=Service.PartyList;
        for(int i=0;i<party.Length;++i)
        {
            var p=party[i];
            if (p==null || p.ContentId==0 || (ulong)p.ContentId==Service.PlayerState.ContentId) continue;
            int row=Named(prompt,ExitWindowText.Clean(p.Name.TextValue),
                ExitWindowText.Clean(p.World.ValueNullable?.Name.ToString()),_rows[1],_rows[2]);
            if (row!=0) return row;
        }
        return 0;
    }

    // IsEnabled dereferences OwnerNode in both API 13 and API 15.
    internal static bool ButtonsReady(AddonSelectYesno* box)
    {
        if (box==null) return false;
        var yes=box->YesButton;
        if (yes==null || yes==box->NoButton || yes->OwnerNode==null || !yes->IsEnabled ||
            (yes->OwnerNode->NodeFlags & NodeFlags.Visible)==0) return false;
        var check=box->ConfirmCheckBox;
        return check==null || check->OwnerNode==null || (check->OwnerNode->NodeFlags & NodeFlags.Visible)==0;
    }

    private static bool Ready(AddonSelectYesno* box) =>
        ButtonsReady(box) && box->YesButton->OwnerNode->IsVisible();

    internal static ReviveOffer? Unique(ReadOnlySpan<ReviveOffer> offers)
    {
        ReviveOffer? candidate=null;
        foreach (var o in offers)
        {
            if (!o.Ready || o.Template is not (112 or 113 or 3787)) continue;
            if (candidate.HasValue && candidate.Value.Window!=o.Window) return null;
            candidate=o;
        }
        return candidate;
    }

    private readonly ReviveOffer[] _offers=new ReviveOffer[5];
    private ReviveOffer? Observe(out int visible)
    {
        visible=0;
        Array.Clear(_offers);
        for(int i=1;i<=_offers.Length;i++)
        {
            var box=(AtkUnitBase*)Service.GameGui.GetAddonByName("SelectYesno",i).Address;
            if(box==null || !box->IsVisible || !box->IsAddonAndNodesReady()) continue;
            ++visible;
            if (!VerifiedQuestion.Read(box,out var prompt)) continue;
            int match=Match(prompt);
            if(match!=0) _offers[i-1]=new(i,box->Id,match,prompt,Ready((AddonSelectYesno*)box));
        }
        return Unique(_offers);
    }

    internal void Tick(RunContext ctx,IPlayerCharacter player)
    {
        long now=Environment.TickCount64;
        if (!_inDeath || _actor!=player.EntityId || _floor!=ctx.Duty.Floor)
        {
            Reset();
            _actor=player.EntityId; _floor=ctx.Duty.Floor; _inDeath=true;
        }
        if(now<_poll) return;
        _poll=now+200;
        try
        {
            if (!Eligible(ctx,player))
            {
                _gate.Prepare(now,null);
                Record(ctx,"not-eligible",now);
                return;
            }
            var candidate=Observe(out int visible);
            int attempt=_gate.Prepare(now,candidate);
            if (candidate is not { } offer)
            {
                Record(ctx,visible==0?"waiting":"no-unique-ready-offer",now);
                return;
            }
            if (attempt==0) return;
            if (!SameParty(ctx.FarmingPlan!) || !Eligible(ctx,player) ||
                Service.LocalPlayer is not {IsDead:true} self || self.EntityId!=_actor ||
                _floor!=ctx.Duty.Floor || Observe(out _)!=offer)
            {
                Record(ctx,"recheck-failed",now,offer);
                return;
            }
            var live=(AtkUnitBase*)Service.GameGui.GetAddonByName("SelectYesno",offer.Instance).Address;
            if(live==null || live->Id!=offer.Window || !live->IsVisible || !live->IsAddonAndNodesReady() ||
                !Ready((AddonSelectYesno*)live) || !VerifiedQuestion.Read(live,out var prompt) || prompt!=offer.Question || !self.IsDead) return;
            _gate.Sent(now);
            ++_sent;
            bool sent;
            if (attempt==1) sent=DeepDungeonUi.Fire(live,0);
            else
            {
                ((AddonSelectYesno*)live)->YesButton->Click();
                sent=true;
            }
            Record(ctx,sent?(attempt==1?"sent":"retry-button"):"not-sent",now,offer);
        }
        catch(Exception ex)
        {
            Record(ctx,"read-failed-"+ex.GetType().Name,now);
        }
    }
}
