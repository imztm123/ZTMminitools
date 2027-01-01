#nullable enable
using System;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using Xunit;
using Policy=DeepDungeon.Fsd.Dalamud.Runtime.Floor.PartyReturnPolicy;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class PartyReturnTests
{
    private static RescueMember Alive(ulong id) => new(id,true,false);
    private static RescueMember Dead(ulong id) => new(id,false,false);
    private static FarmingPlan Plan(uint area,FarmingMode mode=FarmingMode.DeepProgression) =>
        new(mode,SaveUse.Create,1,1,false,false,true,true,false) {
            DungeonId=area,FixedParty=new(true,FixedPartyRole.Leader) };

    [Theory]
    [InlineData(1u,2007187u)]
    [InlineData(2u,2009506u)]
    [InlineData(3u,2013286u)]
    [InlineData(4u,2014755u)]
    public void Known_device_only_for_party_mob_floors(uint area,uint device)
    {
        var p=Plan(area);
        Assert.Equal(device,Policy.ObjectId(area));
        Assert.False(Policy.Enabled(p with {FixedParty=FixedPartyOptions.Disabled},area,21));
        Assert.False(Policy.Enabled(p with {EmergencyTakeover=true},area,21));
        Assert.False(Policy.Enabled(p,area==4?1u:area+1,21));
        Assert.False(Policy.Enabled(p,area,20));
        Assert.False(Policy.Enabled(p,area,p.MaxFloor));
        Assert.False(Policy.Enabled(p,area,0));
        Assert.Equal(area<3,Policy.Enabled(p,area,99));
        Assert.True(Policy.Enabled(p,area,21));
        Assert.True(Policy.Enabled(p with {SummitRush=true},area,21));
        Assert.True(Policy.Enabled(Plan(area,FarmingMode.SpeedLeveling),area,21));
        Assert.True(Policy.Enabled(Plan(area,FarmingMode.Hoard),area,21));
        Assert.False(Policy.Enabled(Plan(area,FarmingMode.Aetherpool),area,21));
        Assert.False(Policy.Enabled(Plan(area,FarmingMode.HoardDiscovery),area,21));
    }

    [Fact]
    public void Order_and_local_slot_do_not_elect_multiple_operators()
    {
        var members=new[]{Alive(401),Dead(102),Alive(603),Alive(3)};
        var sessions=new[]{new PartyReturn(),new PartyReturn(),new PartyReturn(),new PartyReturn()};
        var operated=new System.Collections.Generic.HashSet<ulong>();
        for(int t=0;t<360;t++)
        {
            int hands=0,uses=0;
            for(int i=0;i<4;i++)
            {
                var local=members[i];
                var list=members.Skip(i).Concat(members.Take(i)).ToArray();
                var turn=Policy.Elect(list,18000+t);
                sessions[i].ApplyTurn(turn,local.Key,t*1000L);
                if (sessions[i].Mine) { hands++; Assert.True(local.Alive); }
                if (sessions[i].CanUse(t*1000L)) { uses++; operated.Add(local.Key); }
                Assert.Equal(1,turn.Dead);
            }
            Assert.InRange(hands,0,1);
            Assert.InRange(uses,0,1);
            if (t%60>=50 || t%60<3) Assert.Equal(0,uses);
            else Assert.Equal(1,uses);
        }
        Assert.Equal(3,operated.Count);
    }

    [Fact]
    public void Election_guard_time_covers_small_clock_skew()
    {
        RescueMember[] party=[Alive(9),Dead(6),Alive(1),Alive(2)];
        for (int t=1000;t<2000;t++)
        {
            var a=Policy.Elect(party,t);
            var b=Policy.Elect(party,t+2);
            if(a.CanUse && b.CanUse) Assert.Equal(a.Operator,b.Operator);
        }
    }

    [Fact]
    public void Operator_death_revive_and_incomplete_roster()
    {
        var pair=Policy.Elect([Dead(2),Alive(1)],0);
        Assert.True(pair.CanUse);
        Assert.Equal(1UL,pair.Operator);
        Assert.Equal(3UL,Policy.Elect([Dead(2),Dead(1),Alive(3)],5).Operator);
        Assert.False(Policy.Elect([Dead(2),Dead(1)],8).CanUse);
        Assert.False(Policy.Elect([Alive(2),Alive(1)],8).CanUse);
        Assert.False(Policy.Elect([new(2,false,true),Alive(1)],8).CanUse);
        Assert.False(Policy.Elect([Alive(0),Dead(2)],7).Valid);
        Assert.False(Policy.Elect([Alive(1),Dead(1)],7).Valid);
        Assert.False(Policy.Elect([Alive(1),Dead(2),Alive(3)],0).Valid);
        var state=new PartyReturn();
        state.ApplyTurn(pair,1,0);
        Assert.False(state.CanUse(999));
        state.ApplyTurn(pair,1,1000);
        Assert.True(state.CanUse(1000));
        state.Sent(1000);
        Assert.False(state.CanUse(8999));
        Assert.False(state.AllowFeather(8999,false));
        state.Sent(9000);
        Assert.False(state.CanUse(20000));
        state.ApplyTurn(Policy.Elect([Alive(1),Alive(2)],10),1,20500);
        Assert.False(state.Active);
        Assert.False(state.Mine);
    }

    [Fact]
    public void Ground_lease_releases_on_handoff_danger_or_revive()
    {
        var s=new PartyReturn();
        var mine=Policy.Elect([Dead(2),Alive(1)],0);
        try
        {
            s.ApplyTurn(mine,1,0);
            s.ApplyTurn(mine,1,1000);
            Assert.Equal(0,s.EnsureGround(1100,-7));
            Assert.True(s.HasLease);
            Assert.Equal(0,s.EnsureGround(1500,-7));
            Assert.Equal(0,s.EnsureGround(1550,0));
            Assert.Equal(500,s.EnsureGround(2050,0));
            s.ApplyTurn(new(1,3,true,true),1,2055);
            Assert.False(s.HasLease);
            Assert.False(s.CanUse(2055));
            s.ApplyTurn(mine,1,2100);
            s.ApplyTurn(mine,1,3100);
            s.EnsureGround(3100,-7);
            s.Yield();
            Assert.False(s.HasLease);
            s.EnsureGround(3200,0);
            s.ApplyTurn(new(0,0,false,true),1,3300);
            Assert.False(s.HasLease);
        }
        finally { s.Reset(); }
        Assert.False(FixedPartyOffsetBridge.IsActive("fixed-party:return"));
    }

    [Fact]
    public void Device_must_be_charged_safe_and_actually_at_ground_level()
    {
        Assert.True(Policy.InApproach(2,-7,-7));
        Assert.False(Policy.InApproach(2,7,-7));
        Assert.False(Policy.CanTouch(true,true,true,false,2,0,-7,2000));
        Assert.False(Policy.CanTouch(true,true,true,false,2,7,0,2000));
        Assert.False(Policy.CanTouch(true,true,true,false,2,0,float.NaN,2000));
        Assert.False(Policy.CanTouch(true,true,true,false,2,0,0,499));
        Assert.False(Policy.CanTouch(true,true,true,false,3,0,0,600));
        for(int i=0;i<16;i++)
            Assert.Equal(i==7,Policy.CanTouch((i&1)!=0,(i&2)!=0,(i&4)!=0,(i&8)!=0,2,.4f,0,500));
        Assert.True(Policy.NeedsClearing(12*12,false));
        Assert.False(Policy.NeedsClearing(13*13,false));
        Assert.True(Policy.NeedsClearing(24*24,true));
        Assert.True(Policy.Cost(true,4,1600,false)<Policy.Cost(false,900,1,true));
    }
    [Fact]
    public void Never_click_with_unconfirmed_offset_and_release_on_timeout()
    {
        var mission=new PartyReturn();
        try
        {
            Assert.Equal(0,mission.EnsureGround(1000,-7));
            Assert.Equal(0,mission.EnsureGround(2000,float.NaN));
            Assert.Equal(-1,mission.EnsureGround(4500,-7));
            Assert.False(mission.HasLease);
            Assert.False(Policy.CanTouch(true,true,true,false,1,0,0,-1));
        }
        finally {mission.Reset();}
    }

    [Fact]
    public void Active_operator_waits_for_revive_and_never_duplicates_a_pending_raise()
    {
        var state=new PartyReturn();
        var alive=Alive(21);
        var down=Dead(22);
        var mine=Policy.Elect([alive,down],1);
        state.ApplyTurn(mine,21,1000);
        state.ApplyTurn(mine,21,2300);
        Assert.True(state.Mine);
        Assert.False(state.AllowFeather(2500,true));
        state.ApplyTurn(Policy.Elect([alive,new(22,false,true)],3),21,3000);
        Assert.False(state.CanUse(3000));
        Assert.False(state.AllowFeather(3000,false));
        Assert.True(state.Active);
        state.ApplyTurn(Policy.Elect([alive,Alive(22)],6),21,6000);
        Assert.False(state.Active);
        Assert.False(state.CanUse(6000));
    }
}
