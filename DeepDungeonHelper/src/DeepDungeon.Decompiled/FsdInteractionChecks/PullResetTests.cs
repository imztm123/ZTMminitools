#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class PullResetTests
{
    private static readonly DateTime T=new(2027,1,1,9,31,47,276,DateTimeKind.Utc);
    private const uint Id=1073773074;
    private static readonly Vector3 P=new(-233.4f,0,255.6f),M=new(-229.26678f,0,257.0686f);
    private static PullResetGuard Lost(int count=3,bool damaged=true)
    {
        var g=new PullResetGuard();
        for(int i=0;i<count;i++)g.Lost(Id,Id,T.AddMilliseconds(i*600),P,M,damaged);
        return g;
    }
    private static ResetPullAction Step(PullResetGuard g,int ms=3400,bool idle=true,
        uint hp=45231,uint id=Id,float range=25) =>
        g.Next(id,id,T.AddMilliseconds(ms),P,M,hp,45231,range,idle);

    [Fact]
    public void HoH66_repeated_disengagement_and_full_recovery_in_same_corner_changes_stand()
    {
        var g=new PullResetGuard();
        // 30671 HP before the first loss. The next sampled neutral state was
        // 45231 HP. These are the seven actual releases before that sample.
        foreach(var ms in new[]{0,736,1420,1961,2438,2739,2969})
            g.Lost(Id,Id,T.AddMilliseconds(ms),P,M,ms==0);
        Assert.Equal(ResetPullAction.Reposition,Step(g));
        Assert.True(g.Holding(Id,T.AddSeconds(4)));
        var stands=new FailedAttackStands {Retry=g};
        Assert.True(stands.Blocks(Id,P));
        Assert.True(stands.Blocks(Id,M));
        Assert.False(stands.Blocks(Id+1,P));
        Assert.Equal(ResetPullAction.Hold,Step(g,3500));
        var away=new Vector3(-240.9f,0,252.5f);
        Assert.False(stands.Blocks(Id,away));
        Assert.Equal(ResetPullAction.Release,g.Next(Id,Id,T.AddSeconds(4),away,M,45231,45231,25,true));
        Assert.False(stands.Blocks(Id,P));
        Assert.False(g.Moving);
    }

    [Fact]
    public void Normal_combat_death_single_disengagement_or_target_change_never_triggers()
    {
        Assert.Equal(ResetPullAction.None,Step(Lost(1)));
        Assert.Equal(ResetPullAction.None,Step(Lost(2)));
        Assert.Equal(ResetPullAction.None,Step(Lost(4,false)));
        Assert.Equal(ResetPullAction.None,Step(Lost(),idle:false));
        Assert.Equal(ResetPullAction.None,Step(Lost(),hp:29000));
        Assert.Equal(ResetPullAction.None,Step(Lost(),hp:0));
        Assert.Equal(ResetPullAction.None,Step(Lost(),id:Id+1));
        Assert.Equal(ResetPullAction.None,Step(Lost(),ms:14000));
        var g=Lost();
        Assert.Equal(ResetPullAction.None,g.Next(Id,Id,T.AddSeconds(4),P,M+Vector3.UnitX*5,45231,45231,25,true));
        Assert.Equal(ResetPullAction.None,g.Next(Id,Id,T.AddSeconds(4),P,M,45231,45231,25,true));
    }

    [Fact]
    public void Same_frame_notifications_do_not_count_as_new_attempts()
    {
        var g=new PullResetGuard();
        for(int i=0;i<200;i++) g.Lost(Id,Id,T,P,M,true);
        Assert.Equal(1,g.Drops);
        Assert.Equal(ResetPullAction.None,Step(g));
        g.Reset();
        Assert.Equal(0,g.Drops);
    }

    [Fact]
    public void Fight_or_safety_request_interrupts_the_move_even_with_unchanged_hp()
    {
        var g=Lost(5,false);
        Assert.Equal(ResetPullAction.Reposition,Step(g));
        Assert.Equal(ResetPullAction.None,Step(g,3600,false));
        Assert.False(g.Holding(Id,T.AddSeconds(4)));
        Assert.False(g.Cooling(Id,T.AddSeconds(4)));
        Assert.False(g.Blocks(Id,P));
    }

    [Fact]
    public void Failed_stand_is_bounded_and_cannot_lock_out_a_different_enemy_or_floor()
    {
        var g=Lost();
        Assert.Equal(ResetPullAction.Reposition,Step(g,range:3));
        Assert.False(g.Blocks(Id,M));
        Assert.Equal(ResetPullAction.Cooldown,Step(g,8500));
        Assert.False(g.Moving);
        Assert.True(g.Cooling(Id,T.AddSeconds(10)));
        Assert.False(g.Cooling(Id+1,T.AddSeconds(10)));
        Assert.False(g.Cooling(Id,T.AddSeconds(29)));
        g.Reset();
        Assert.False(g.Cooling(Id,T.AddSeconds(10)));
    }

    [Fact]
    public void Repeated_resets_after_a_reposition_yield_to_other_objectives()
    {
        var g=Lost();
        Assert.Equal(ResetPullAction.Reposition,Step(g));
        var p=P-Vector3.UnitX*7;
        Assert.Equal(ResetPullAction.Release,g.Next(Id,Id,T.AddSeconds(4),p,M,45231,45231,25,true));
        foreach(int sec in new[]{5,6,7}) g.Lost(Id,Id,T.AddSeconds(sec),p,M,true);
        Assert.Equal(ResetPullAction.Cooldown,g.Next(Id,Id,T.AddSeconds(7),p,M,45231,45231,25,true));
    }
    private sealed class Corner : INavigationGrid
    {
        public int Width=>96;
        public int Height=>96;
        public (int x,int y) WorldToGrid(Vector3 p) =>
            ((int)((p.X-P.X)*2+48),(int)((p.Z-P.Z)*2+48));
        public Vector3 GridToWorld(int x,int y) => P+new Vector3((x-48)*.5f+.25f,0,(y-48)*.5f+.25f);
        public bool IsFree(int x,int y)=>x>=0 && y>=0 && x<Width && y<Height && CanStand(GridToWorld(x,y));
        public bool CanStand(Vector3 p)=>p.X<M.X+.25f && p.Z<M.Z+.5f && Math.Abs(p.X-P.X)<23 && Math.Abs(p.Z-P.Z)<23;
        public bool CanTraverse(Vector3 a,Vector3 b)=>CanStand(a)&&CanStand(b);
    }

    [Fact]
    public void Normal_attack_planner_leaves_the_reset_point_on_a_walkable_grid()
    {
        var g=Lost();
        var stands=new FailedAttackStands();
        var region=AttackRegionGoal.Create((_,p)=>p,(p,target,r,_)=>
            !stands.Blocks(Id,p) && Vector3.Distance(p,target)<=r);
        region.Observe(Id,M,23,25,-7);
        var grid=new Corner();
        var planner=new NavigationPlanner();
        var q=new NavigationRequest(T,new(P.X,P.Z),new(M.X,M.Z),23f,6f,grid){Region=region};
        planner.Plan(q,default);
        Assert.True(region.Holding);
        Assert.Equal(ResetPullAction.Reposition,Step(g));
        region.Reject(P);
        for(int i=0;i<30 && region.Path==null;i++)
        {
            stands.Retry=g;
            planner.Plan(q with {Now=T.AddMilliseconds(3400+i*50)},default);
            stands.Retry=null;
        }
        Assert.False(region.Holding);
        Assert.NotNull(region.Path);
        var end=region.Path!.Points[^1];
        Assert.True(grid.CanStand(end));
        Assert.InRange(Vector3.Distance(end,M),9,25);
        Assert.False(g.Blocks(Id,end));
    }

}
