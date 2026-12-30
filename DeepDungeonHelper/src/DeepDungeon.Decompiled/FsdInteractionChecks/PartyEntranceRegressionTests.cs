using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class PartyEntranceRegressionTests
{
    private static readonly FarmingMode[] Modes =
        [FarmingMode.DeepProgression, FarmingMode.Hoard, FarmingMode.SpeedLeveling];

    private static TeamRoster Assign(ulong[] ids,ulong self,ulong leader)
    {
        Assert.True(TeamRoster.TryAssign(ids,self,leader,self==leader ? FixedPartyRole.Leader :
            FixedPartyRole.Member,out var team,out var error),error);
        return team;
    }

    private static EntranceMember[] Actors(EntranceRoute r,int size) =>
        Enumerable.Range(1,size).Select(i=>new EntranceMember(r.Zone,(uint)i,(uint)i,true,true,31,r.Origin+Vector3.UnitX)).ToArray();

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Real_roster_through_arrival_and_final_scan(uint dungeon)
    {
        Assert.True(EntranceRoute.TryGet(dungeon,out var r));
        foreach(var mode in Modes)
        foreach(bool auto in new[]{false,true})
        foreach(int size in new[]{2,3,4})
        foreach(int leader in new[]{0,size-1})
        {
            var ids=Enumerable.Range(1,size).Select(i=>(ulong)i).ToArray();
            var team=Assign(ids,ids[leader],ids[leader]);
            Assert.Equal(size,team.PartySize);
            Assert.Equal(size-1,team.Count);
            Assert.Equal(-1,team.Index);
            int expected=mode==FarmingMode.SpeedLeveling ? 0 : team.Count+1;
            Assert.True(EntrancePartyScan.TryBind(team,team.Key,size,ref expected));
            Assert.Equal(size,expected);
            var actors=Actors(r,size);
            EntrancePartyScan Scan()=>EntrancePartyScan.Inspect(team,team.Key,expected,mode,r,r.Origin,actors);
            var state=new EntranceRouteState();
            EntranceStep Tick(long now)=>state.Next(now,r,r.Zone,auto,false,false,false,false,
                actors[leader].Position,r.Origin,true,Scan().Complete);
            if(auto)
                Assert.Equal(EntranceStep.Crystal,state.Next(0,r,42,true,false,false,false,false,default,null,true,false));
            Assert.Equal(EntranceStep.Verify,Tick(1000));
            Assert.Equal(EntranceStep.Verify,Tick(1399));
            Assert.Equal(EntranceStep.Gather,Tick(1400));
            Assert.Equal(EntranceStep.Gather,Tick(2049));
            Assert.Equal(EntranceStep.Ready,Tick(2050));
            Assert.Equal(size,Scan().Nearby);
            Assert.True(Scan().Complete);

            int peer=leader==0 ? size-1 : 0;
            var ok=actors[peer];
            foreach(var bad in new[]{
                ok with{Zone=42}, ok with{Loaded=false}, ok with{LoadedEntity=0},
                ok with{Entity=99}, ok with{Alive=false}, ok with{Position=r.Origin+Vector3.UnitX*5.6f},
                ok with{Position=r.Origin+Vector3.UnitY*2.6f}, ok with{Position=r.Origin+new Vector3(5.3f,2,0)},
                ok with{Position=new Vector3(float.NaN)}
            })
            {
                actors[peer]=bad;
                var result=Scan();
                Assert.False(result.Complete);
                Assert.Equal(peer+1,result.MissingSlot);
                Assert.Equal(size-1,result.Nearby);
                Assert.NotNull(result.Reason);
            }
            // A member left after Ready. They are already back by the next poll.
            state.InvalidateArrival();
            actors[peer]=ok;
            Assert.Equal(EntranceStep.Verify,Tick(2100));
            Assert.Equal(EntranceStep.Gather,Tick(2500));
            actors[peer]=ok with{Loaded=false};
            Assert.Equal(EntranceStep.Gather,Tick(3100));
            actors[peer]=ok;
            Assert.Equal(EntranceStep.Gather,Tick(3200));
            Assert.Equal(EntranceStep.Gather,Tick(3849));
            Assert.Equal(EntranceStep.Ready,Tick(3850));
            Assert.False(EntrancePartyScan.Inspect(team,team.Key,size-1,mode,r,r.Origin,actors).Complete);
            var changed=(ulong[])ids.Clone();changed[peer]=55;
            Assert.False(EntrancePartyScan.Inspect(Assign(changed,ids[leader],ids[leader]),team.Key,size,
                mode,r,r.Origin,actors).Complete);

            var member=Assign(ids,ids[peer],ids[leader]);
            Assert.Equal(size,member.PartySize);
            Assert.False(EntrancePartyScan.Inspect(member,team.Key,size,mode,r,r.Origin,actors).Complete);
            var local=new EntranceRouteState();
            EntranceStep Local(long t)=>local.Next(t,r,r.Zone,auto,false,false,false,false,
                actors[peer].Position,r.Origin,false,false);
            Assert.Equal(EntranceStep.Verify,Local(0));
            Assert.Equal(EntranceStep.Ready,Local(400));

            state=new EntranceRouteState();
            Assert.Equal(EntranceStep.Verify,Tick(5000));
            Assert.Equal(EntranceStep.Gather,Tick(5400));
            Assert.Equal(EntranceStep.Ready,Tick(6050));
        }
    }

    [Fact]
    public void Loading_job_and_invalid_rosters_have_no_usable_arrival()
    {
        Assert.Equal(0,default(TeamRoster).PartySize);
        int invalid=0;
        Assert.False(EntrancePartyScan.TryBind(default,null,0,ref invalid));
        Assert.Equal(0,invalid);
        Assert.False(EntrancePartyScan.Matches(default,null,0));
        Assert.True(EntranceRoute.TryGet(4,out var r));
        var team=Assign([1,2],1,1);
        var actors=Actors(r,2);
        actors[1]=actors[1] with {Job=0};
        var waiting=EntrancePartyScan.Inspect(team,team.Key,2,FarmingMode.DeepProgression,r,r.Origin,actors);
        Assert.Equal("job-loading",waiting.Reason);
        Assert.False(waiting.Complete);
        Assert.Null(EntrancePartyScan.Pending("roster").Nearby);
        Assert.False(EntrancePartyScan.Inspect(team,team.Key,2,FarmingMode.DeepProgression,r,r.Origin,actors.AsSpan(0,1)).Complete);
        Assert.False(EntrancePartyScan.Matches(Assign([1,2],2,2),team.Key,2));
        Assert.False(EntrancePartyScan.Matches(team with{Count=4},team.Key,5));
        Assert.False(EntrancePartyScan.Matches(team with{Leader=0},team.Key,2));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Leader_still_waits_for_peers_only_and_all_rooms_have_one_owner(int size)
    {
        var ids=Enumerable.Range(1,size).Select(i=>(ulong)i).ToArray();
        ulong boss=ids[^1];
        var roster=Assign(ids,boss,boss);
        var replies=new Dictionary<ulong,DateTime>();
        var now=DateTime.UtcNow;
        Assert.False(TeamLobby.RegisterReply(replies,"R:abcd",boss,boss,"abcd",now));
        var owners=new int[20];
        for(int i=0;i<size-1;i++)
        {
            var member=Assign(ids,ids[i],boss);
            Assert.Equal(roster.Key,member.Key);
            Assert.Equal(i,member.Index);
            Assert.True(TeamLobby.RegisterReply(replies,"R:abcd",ids[i],boss,"abcd",now));
            var plan=new FarmingPlan(FarmingMode.Hoard,SaveUse.Create,1,1,false,true,true,true,true)
                {DungeonId=4,FixedParty=new(true,FixedPartyRole.Member),MemberCount=member.Count,MemberIndex=member.Index};
            var work=FloorWorkPolicyBuilder.Build(plan,new RunOptions());
            for(int rank=0;rank<owners.Length;rank++)
                if(TeamPolicy.OwnsRoom(rank,owners.Length,work.MemberIndex,work.MemberCount)) owners[rank]++;
        }
        Assert.All(owners,count=>Assert.Equal(1,count));
        Assert.Equal(roster.Count,TeamLobby.ReadyCount(replies,now));
        Assert.Equal(0,TeamLobby.ReadyCount(replies,now.AddSeconds(18)));
        Assert.False(TeamLobby.RegisterReply(replies,"R:abcd",ids[0],boss,"next",now));
    }
}
