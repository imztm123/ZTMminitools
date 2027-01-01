#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal static class PartyPresence
{
    internal static bool Alive(int expected)
    {
        if (expected is <2 or >4 || Service.PartyList.Length!=expected || Service.LocalPlayer?.IsDead!=false)
            return false;
        for(int i=0;i<expected;i++)
        {
            var p=Service.PartyList[i];
            if(p==null || p.ContentId==0 || p.CurrentHP==0 || p.MaxHP==0 ||
                p.GameObject?.IsDead==true || p.Territory.RowId!=0 && p.Territory.RowId!=Service.ClientState.TerritoryType)
                return false;
        }
        return true;
    }

    internal static bool Snapshot(FarmingPlan plan,DutyState duty,out ManualIdentity identity,out bool alive,bool pausing=false)
    {
        identity=default; alive=false;
        if (Service.LocalPlayer is not { } player || duty.IsTransitioning || duty.StateReadFailed ||
            !duty.IsInDuty || plan.DungeonId!=duty.DungeonId || DutyState.IsClientTransitioning) return false;
        var who=CreatedSaveProof.Current();
        string group="";
        if (plan.FixedParty.Enabled)
        {
            if (TeamRoster.TryRead(plan.Mode,plan.FixedParty.Role,out var team,out _) &&
                (!plan.IsTeam || team.Key==plan.TeamRoster))
            {
                group=team.Key;
                alive=Alive(team.PartySize);
            }
            else if (pausing && plan.IsTeam && !string.IsNullOrEmpty(plan.TeamRoster))
                group=plan.TeamRoster; // May yield controls, never resume on missing roster data.
            else return false;
        }
        else
        {
            if (Service.PartyList.Length>1 && !plan.EmergencyTakeover) return false;
            alive=!player.IsDead;
        }
        identity=new(who.Actor,who.Job,duty.DungeonId,duty.Floor,Service.ClientState.TerritoryType,group,duty.DutyStarted);
        return identity.Matches(identity);
    }
}
