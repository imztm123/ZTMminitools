#nullable enable
using System;
using System.Threading;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using Lumina.Excel.Sheets;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// A short-lived listener for a single attempted interaction. A synchronous native
// event may precede return from InteractWith. Discard the listener on rejection.
internal sealed class SummitRewardObserver : IDisposable
{
    internal readonly SummitReceipt Receipt;
    private readonly NativeDeepDungeonLogMessageSource _source;
    private readonly long _start;
    private readonly bool _party;
    private readonly string _player;
    private readonly bool _soloRow, _partyRow;
    private int _signals;
    private bool _attached;
    internal uint StackLimit { get; }
    internal SummitSignal Signals => (SummitSignal)Volatile.Read(ref _signals);

    internal SummitRewardObserver(RunContext ctx,NativeDeepDungeonLogMessageSource source,
        uint baseId,ulong target,uint item,int before)
    {
        _source=source;
        _start=Environment.TickCount64;
        _party=ctx.FarmingPlan?.IsTeam==true;
        _player=Service.LocalPlayer?.Name.TextValue ?? "";
        Receipt=new(ctx.Duty.DungeonId,ctx.Duty.Floor,baseId,target,item,before,
            ctx.Duty.SummitBonusItem,CreatedSaveProof.Current(),ctx.DutyCompletionSequence,_start);
        try
        {
            StackLimit=Service.DataManager.GetExcelSheet<Item>().GetRow(item).StackSize;
            var log=Service.DataManager.GetExcelSheet<LogMessage>();
            _soloRow=log.GetRowOrDefault(7279) is { } solo && solo.LogKind.RowId==57;
            _partyRow=log.GetRowOrDefault(7280) is { } party && party.LogKind.RowId==57;
            _attached=true;
            _source.MessageReceived+=Native;
            ChatEvents.Message+=Chat;
        }
        catch { Dispose(); } // The independent director and inventory checks still work.
    }

    internal static SummitSignal Discovery(in NativeDeepDungeonLogMessage m,uint expected,
        bool party,bool soloRow,bool partyRow)
    {
        if (m.HasString || m.ParameterCount==0 || m.Value1==0 ||
            !(m.Id==7279 && soloRow || m.Id==7280 && party && partyRow)) return SummitSignal.None;
        return m.Value1==expected ? SummitSignal.Discovery : SummitSignal.Conflict;
    }

    private bool Receiving => _attached && Environment.TickCount64-_start is >=0 and <=10000;
    private void Native(NativeDeepDungeonLogMessage message)
    {
        if (message.Id is not (7279 or 7280) || !Receiving) return;
        Interlocked.Or(ref _signals,(int)Discovery(in message,Receipt.Item,_party,_soloRow,_partyRow));
    }

    // The original game message must contain an actual item link. Never parse
    // displayed text, a player's chat line, or an unrelated party member's item.
    private void Chat(IChatMessage message)
    {
        if (!Receiving || !_soloRow || message.LogKind!=XivChatType.SystemMessage ||
            !message.OriginalSender.IsEmpty || _player.Length==0) return;
        try
        {
            var raw=SeString.Parse(message.OriginalMessage.Data.Span);
            uint? link=null;
            foreach (var payload in raw.Payloads)
            {
                if (payload is not ItemPayload item) continue;
                if (link.HasValue) return;
                link=item.RawItemId;
            }
            if (link==Receipt.Item && SelfNotice(raw.TextValue,_player))
                Interlocked.Or(ref _signals,(int)SummitSignal.LinkedItem);
        }
        catch { /* Unreadable or unsupported payloads are not proof. */ }
    }

    internal static bool SelfNotice(string text,string actor) =>
        actor.Length>0 && (text.StartsWith(actor+"发现了",StringComparison.Ordinal) ||
        text.StartsWith(actor+"發現了",StringComparison.Ordinal) ||
        text.StartsWith("You discover ",StringComparison.Ordinal));

    public void Dispose()
    {
        if (!_attached) return;
        _attached=false;
        _source.MessageReceived-=Native;
        ChatEvents.Message-=Chat;
    }
}
