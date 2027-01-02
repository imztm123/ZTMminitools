#nullable enable
using System;
using Dalamud.Memory;
using Dalamud.Utility;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using OmenTools.Extensions;
using ErrorRow=Lumina.Excel.Sheets.Error;
using LobbyRow=Lumina.Excel.Sheets.Lobby;
using WorldRow=Lumina.Excel.Sheets.World;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Lobby;

// Framework thread only. No retained UI pointers, exported names or raw dialog strings.
internal sealed unsafe class LobbyClientUi
{
    private const string Characters="_CharaSelectListMenu";
    private string[]? _loginTemplates;
    private string[]? _errors;
    private static readonly uint[] ErrorIds=[16000,13001,13006,13002,13206];

    private static bool Visible(string name,out AtkUnitBase* ui) =>
        DeepDungeonUi.TryGetVisibleAddon(name,out ui) && ui!=null && ui->IsReady &&
        ui->RootNode!=null && ui->UldManager.NodeList!=null;

    private static bool Actionable(AtkComponentButton* button) =>
        button!=null && button->OwnerNode!=null && button->IsEnabled && button->OwnerNode->IsVisible();

    private static bool OtherMenu => DeepDungeonUi.IsAddonVisible("LobbyDKT") ||
        DeepDungeonUi.IsAddonVisible("LobbyDKTCheck") || DeepDungeonUi.IsAddonVisible("SelectString") ||
        DeepDungeonUi.IsAddonVisible("CharaMake") || DeepDungeonUi.IsAddonVisible("SelectOk");

    private bool LoginQuestion(AtkUnitBase* box,string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !VerifiedQuestion.Read(box,out var question)) return false;
        if (_loginTemplates==null)
        {
            var sheet=Service.DataManager.GetExcelSheet<LobbyRow>();
            _loginTemplates=Array.ConvertAll(new uint[]{25,95,96},id=>sheet.GetRowOrDefault(id)?.Text.ToString()??"");
        }
        foreach(var t in _loginTemplates)
            if (LobbyMessages.Login(question,t,name)) return true;
        return false;
    }

    private LobbyPrompt Identify(AtkUnitBase* box)
    {
        if (_errors==null)
        {
            var sheet=Service.DataManager.GetExcelSheet<ErrorRow>();
            _errors=Array.ConvertAll(ErrorIds,id=>sheet.GetRowOrDefault(id)?.Unknown0.ToString()??"");
        }
        var nodes=&box->UldManager;
        if (nodes->NodeList==null || nodes->NodeListCount is 0 or >128) return LobbyPrompt.Unexpected;
        for (int i=0;i<nodes->NodeListCount;i++)
        {
            var node=nodes->NodeList[i];
            if (node==null || node->Type!=NodeType.Text || !node->IsVisible()) continue;
            string text=VerifiedQuestion.Text((AtkTextNode*)node);
            for(int j=0;j<_errors.Length;++j)
            {
                if (ErrorIds[j]==13206 && LobbyMessages.Queue(text,_errors[j])) return LobbyPrompt.Queue;
                if (!LobbyMessages.Message(text,_errors[j])) continue;
                return ErrorIds[j] switch
                {
                    LobbyMessages.Lost => LobbyPrompt.Connection,
                    13001 or 13006 => LobbyPrompt.LobbyError,
                    13206 => LobbyPrompt.Queue,
                    _ => LobbyPrompt.Busy
                };
            }
        }
        return LobbyPrompt.Unexpected;
    }

    // World-menu order is the displayed order, not the Excel row number.
    private static int WorldIndex(AgentLobby* agent,ushort world)
    {
        var worlds=agent->LobbyData.LobbyUIClient.CurrentDataCenterWorlds;
        if (worlds.Count is <=0 or >64) return -1;
        int matches=0;
        for(int i=0;i<worlds.Count;i++) if(worlds[i].Id==world) ++matches;
        if (matches!=1) return -1;
        var name=Service.DataManager.GetExcelSheet<WorldRow>().GetRowOrDefault(world)?.Name.ToString();
        var module=RaptureAtkModule.Instance();
        if (string.IsNullOrWhiteSpace(name) || module==null) return -1;
        var names=module->GetStringArrayData(1);
        if (names==null || names->StringArray==null || names->Size is <1 or >4096) return -1;
        int found=-1;
        for(int i=0;i<Math.Min(8,names->Size);++i)
        {
            var data=names->StringArray[i];
            if (!data.HasValue) continue;
            string raw=MemoryHelper.ReadSeStringNullTerminated((nint)data.Value).TextValue;
            if (!string.Equals(raw.Trim(),name,StringComparison.OrdinalIgnoreCase)) continue;
            if (found!=-1) return -1;
            found=i;
        }
        return found;
    }

    internal static LobbyView Roster(AgentLobby* agent,LoginCharacter target,bool list)
    {
        ushort world=agent->WorldId;
        ushort destination=target.World;
#if !DDH_TW
        // API 13 exposes the active world's rows, not the data-center roster.
        var directory=agent->LobbyData.LobbyUIClient.CurrentDataCenterCharacters;
        if(directory.Count is >=1 and <=256)
        {
            int matches=0;
            for(int i=0;i<directory.Count;i++)
            {
                ref var row=ref directory[i];
                if (row.ContentId!=target.Id || row.DeletedFlag!=0 || row.CurrentWorldId==0) continue;
                if (++matches>1) return new(Ambiguous:true);
                destination=row.CurrentWorldId;
            }
        }
#endif
        var view=new LobbyView(List:list,World:world,Destination:destination,Selected:agent->SelectedCharacterContentId);
        if (world==0) return view;
        var entries=agent->LobbyData.CharaSelectEntries;
        LobbyChoice choice=default;
        if(entries.Count is <0 or >64) return view with {Ambiguous=true};
        for(int i=0;i<entries.Count;i++)
        {
            var row=entries[i].Value;
            if(row==null || row->ContentId!=target.Id) continue;
            if(choice.Id!=0 || row->HomeWorldId==0 || row->CurrentWorldId!=world ||
                row->LoginFlags!=CharaSelectCharacterEntryLoginFlags.None)
                return view with {Ambiguous=true};
            choice=new(row->ContentId,world,i,row->NameString);
        }
        if(choice.Id!=0) return view with {Choice=choice,Destination=world};
        if(list && destination!=0 && destination!=world)
            return view with {WorldIndex=WorldIndex(agent,destination)};
        return view;
    }

    internal LobbyPrompt DisconnectNotice(bool auto,bool protect)
    {
        if (!Visible("Dialogue",out var dialog) || DeepDungeonUi.IsAddonVisible("SelectYesno")) return LobbyPrompt.None;
        var p=Identify(dialog);
        return p==LobbyPrompt.Connection && auto || p==LobbyPrompt.LobbyError && protect ? p : LobbyPrompt.None;
    }

    internal bool DismissDisconnect(LobbyPrompt p)
    {
        if (!Visible("Dialogue",out var dialog) || p is not (LobbyPrompt.Connection or LobbyPrompt.LobbyError)
            || DeepDungeonUi.IsAddonVisible("SelectYesno") || Identify(dialog)!=p) return false;
        var ok=dialog->GetComponentButtonById(4);
        if (!Actionable(ok)) return false;
        ok->Click();
        return true;
    }

    internal LobbyView Read(LoginCharacter target,bool watchingQueue)
    {
        if (Service.ClientState.IsLoggedIn || Service.LocalPlayer!=null) return new(Busy:true);
        bool dialog=Visible("Dialogue",out var box);
        bool prompt=Visible("SelectYesno",out var question);
        if (OtherMenu || (dialog && prompt)) return new(Prompt:LobbyPrompt.Unexpected);
        if (dialog) return new(Prompt:Identify(box));
        bool title=Visible("_TitleMenu",out _);
        bool list=Visible(Characters,out _);
        if(!list && !prompt && !watchingQueue) return new(Title:title,Busy:!title);
        var agent=AgentLobby.Instance();
        if (agent==null || agent->IsLoggedIntoZone) return new(Busy:true);
        if (!title && !prompt && agent->QueuePosition>0) return new(Queued:true);
        if (title && !list && !prompt) return new(Title:true);
        if (!list && !prompt) return new(Busy:true);
        if (!target.Valid) return new(Busy:true);
        var view=Roster(agent,target,list);
        if (prompt)
        {
            var accept=((AddonSelectYesno*)question)->YesButton;
            return view with { Prompt=LoginQuestion(question,view.Choice.Name)?LobbyPrompt.Login:LobbyPrompt.Unexpected,
                Busy=!Actionable(accept) };
        }
        return view with {Title=title,Busy=agent->TemporaryLocked};
    }

    internal static (int evt,int count,ulong kind) MenuEvent(RejoinAction action) => action switch
    {
        RejoinAction.Start => (4,1,0),
        RejoinAction.World => (25,3,0),
        RejoinAction.Select or RejoinAction.Reselect => (21,2,0),
        RejoinAction.RefreshRow => (29,3,0),
        RejoinAction.Confirm or RejoinAction.SubmitSelected => (0,1,3),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    internal static void WriteMenu(AtkValue* args,int count,int eventId,int argument)
    {
        for(int i=0;i<count;i++)
        {
            args[i]=default;
            args[i].SetInt(i==0?eventId:i==count-1?argument:0);
        }
    }

    private static void SendUi(AgentLobby* agent,RejoinAction action,int argument=0)
    {
        var (eventId,count,kind)=MenuEvent(action);
        AtkValue result=default;
        AtkValue* args=stackalloc AtkValue[3];
        WriteMenu(args,count,eventId,argument);
        agent->ReceiveEvent(&result,args,(uint)count,kind);
    }

    internal bool Dispatch(RejoinAction action,LoginCharacter target,in LobbyView before)
    {
        if (action==RejoinAction.None || Service.ClientState.IsLoggedIn || Service.LocalPlayer!=null) return false;
        // Read the current UI again right at the action boundary. Never keep a
        // mutable row index alive during a reload or fall back to slot zero.
        var live=Read(target,false);
        if (live!=before || live.Busy || live.Queued || live.Ambiguous) return false;
        if (action==RejoinAction.Acknowledge && live.Prompt is
            LobbyPrompt.Connection or LobbyPrompt.LobbyError or LobbyPrompt.Busy && Visible("Dialogue",out var dialog))
        {
            var ok=dialog->GetComponentButtonById(4);
            if (!Actionable(ok)) return false;
            ok->Click();
            return true;
        }
        var agent=AgentLobby.Instance();
        if (agent==null || !target.Valid) return false;
        if(action==RejoinAction.Start && live.Title && !live.List)
        {
            SendUi(agent,action);
            return true;
        }
        if(action==RejoinAction.World && live.List && live.WorldIndex is >=0 and <8)
        {
            SendUi(agent,action,live.WorldIndex);
            return true;
        }
        if (!live.Choice.Matches(target.Id) || live.Choice.World!=agent->WorldId) return false;
        if ((action is RejoinAction.Select or RejoinAction.Reselect or RejoinAction.RefreshRow) && live.List && Visible(Characters,out var menu))
        {
#if DDH_TW
            var (eventId,count,_)=MenuEvent(action);
            return count==3 ? DeepDungeonUi.Fire(menu,eventId,0,live.Choice.Slot)
                : DeepDungeonUi.Fire(menu,eventId,live.Choice.Slot);
#else
            SendUi(agent,action,live.Choice.Slot);
            return true;
#endif
        }
#if !DDH_TW
        if (action==RejoinAction.SubmitSelected && live.Prompt==LobbyPrompt.None && live.List &&
            agent->SelectedCharacterContentId==target.Id)
        {
            SendUi(agent,action);
            return true;
        }
#endif
        if (action!=RejoinAction.Confirm || live.Prompt!=LobbyPrompt.Login ||
            !Visible("SelectYesno",out var prompt)) return false;
        var yes=((AddonSelectYesno*)prompt)->YesButton;
        if (!Actionable(yes)) return false;
#if DDH_TW
        // API 13's SelectYesno helper confirms via callback 0 on this dialog.
        return DeepDungeonUi.Fire(prompt,0);
#else
        // API 15 Lobby event 3 is the login confirmation. Issue it only for
        // our verified character and the localized login question.
        SendUi(agent,action);
        return true;
#endif
    }
}
