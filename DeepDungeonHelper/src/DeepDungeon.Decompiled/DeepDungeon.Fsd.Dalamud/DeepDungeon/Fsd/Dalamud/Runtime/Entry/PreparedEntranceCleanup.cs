#nullable enable
using System;
using System.Numerics;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// Only before travel hands control to DungeonEntryController. An old entrance
// page can itself keep OccupiedInQuestEvent set and prevent that handoff.
internal sealed class PreparedEntranceCleanup
{
    private (string Addon,ushort Id,nint Address) _last;
    private long _seen, _next, _nextReport;
    private int _attempts;

    internal static bool Applies(FarmingPlan plan, bool handedOff, bool transferring, uint zone,
        EntranceRoute route, Vector3 player) =>
        plan.ReusesSave && plan.SaveUse==SaveUse.Prepared && !plan.EmergencyTakeover &&
        !handedOff && !transferring && zone!=0 && zone==route.Zone && route.Area==plan.DungeonId &&
        Vector3.DistanceSquared(player,route.Origin)<=100f;

    internal static bool Owned(EntryUiKind kind,bool queue,bool atNpc,bool readList) =>
        !queue && atNpc && (kind is EntryUiKind.EntranceMenu or EntryUiKind.PartyChoice or
            EntryUiKind.FloorChoice or EntryUiKind.SoloExplanation or
            EntryUiKind.FixedPartyConfirmation or EntryUiKind.SoloConfirmation ||
            kind==EntryUiKind.ReadSaves && readList);

    internal bool TryDispatch(string addon,ushort id,nint address,long now)
    {
        if (id==0 || address==0) return false;
        if (_last!=(addon,id,address))
        {
            _last=(addon,id,address);
            _seen=now;
            return false;
        }
        if (now-_seen<250 || now<_next || _attempts>=8) return false;
        _attempts++;
        _next=now+750;
        return true;
    }

    internal unsafe string? Inspect(RunContext ctx, in EntranceRoute route, Vector3 player, Vector3? npc, long now)
    {
        if (DeepDungeonUi.IsAddonVisible("ContentsFinderConfirm") ||
            EntryUiReader.QueuePending(ContentsFinder.Instance())) return "queue";
        if (DeepDungeonUi.IsAddonVisible("ContextIconMenu")) return "other-dialog";
        if (!DeepDungeonUi.IsAddonVisible("DeepDungeonMenu") &&
            !DeepDungeonUi.IsAddonVisible("DeepDungeonSaveData") &&
            !DeepDungeonUi.IsAddonVisible("SelectYesno") &&
            !EntryUiReader.TryGetActiveAddon("SelectString",out _) &&
            !DeepDungeonUi.IsAddonVisible("Talk") && !DeepDungeonUi.IsAddonVisible("EventTalk"))
        {
            _last=default;
            return null;
        }
        if (!PtEntryText.TryForDungeon(route.Area,out var text)) return "entry-text";
        var ui=EntryUiReader.Read(text,ctx.FarmingPlan?.StartFloor??0);
        if (ui.Kind==EntryUiKind.None || ui.Address==0) return "dialog-loading";
        if (!EntryUiReader.TryGetActiveAddon(ui.Addon,out var active) || (nint)active!=ui.Address ||
            active->Id!=ui.AddonId || !active->IsAddonAndNodesReady()) return "dialog-loading";
        // A prepared run has no start-floor choice (StartFloor == 0). A leftover
        // page can still be identified by its full title and every floor label.
        var kind=ui.Kind;
        bool readList=ui.Addon=="DeepDungeonSaveData" && EntryUiReader.IsReadList(active,text);
        if (readList) kind=EntryUiKind.ReadSaves; // Closing a read list needs no slot selection.
        if (ui.Addon=="SelectString" && kind==EntryUiKind.Unknown &&
            EntryUiReader.TryReadMenu(active,out var options,out _) && options.Length>=2 &&
            options.All(text.IsKnownFloorLabel))
        {
            for (int i=0;i<Math.Min(96,(int)active->AtkValuesCount);i++)
                if (EntryUiReader.StringAt(active,i)==text["ENTER_WHICH_Q"]) {kind=EntryUiKind.FloorChoice;break;}
        }
        // The live entrance NPC often ceases to be targetable in its own dialog.
        // A matching dungeon id + menu/read-list title can also identify it.
        bool near = EntranceRoute.Near(player,npc??route.Origin);
        bool anchored = ui.Addon is "DeepDungeonMenu" or "DeepDungeonSaveData" ||
            ui.Kind==EntryUiKind.SoloExplanation ||
            Service.TargetManager.Target is { } target && route.MatchesNpc(target.BaseId,target.Position) ||
            DeepDungeonUi.TryGetVisibleAddon("DeepDungeonMenu",out var menu) &&
                menu->IsAddonAndNodesReady() && EntryUiReader.IntAt(menu,3)==route.Area ||
            DeepDungeonUi.TryGetVisibleAddon("DeepDungeonSaveData",out var data) &&
                EntryUiReader.IsReadList(data,text);
        if (!Owned(kind,ui.QueuePending,near && anchored,readList))
        {
            _last=default;
            if (now>=_nextReport)
            {
                _nextReport=now+5000;
                ctx.RecordDiagnostic?.Invoke("entrance-dialog-wait",new {area=route.Area,ui.Addon,kind=ui.Kind.ToString(),
                    near,anchored,ui.QueuePending,ui.ConfirmDisabled,mode=ctx.FarmingPlan?.Mode.ToString()});
            }
            return ui.Kind==EntryUiKind.Incomplete ? "dialog-loading" : "other-dialog";
        }
        if (ui.Addon=="SelectYesno")
        {
            var no=((AddonSelectYesno*)active)->NoButton;
            if (no==null || !no->IsEnabled) return "dialog-loading";
        }
        if (!TryDispatch(ui.Addon,ui.AddonId,ui.Address,now))
            return _attempts>=8 ? "close-limit" : "entry-dialog";
        bool sent;
        if (ui.Addon=="SelectYesno")
            sent=DeepDungeonUi.Fire(active,1); // Only decline a verified old entry. Never accept or reset.
        else if (ui.Addon=="SelectString") { active->FireCloseCallback(); sent=true; }
        else sent=active->Close(fireCallback:true);
        ctx.RecordDiagnostic?.Invoke("entrance-dialog-cleanup",new {
            area=route.Area,mode=ctx.FarmingPlan?.Mode.ToString(),ui.Addon,kind=kind.ToString(),attempt=_attempts,sent });
        return "entry-dialog";
    }
}
