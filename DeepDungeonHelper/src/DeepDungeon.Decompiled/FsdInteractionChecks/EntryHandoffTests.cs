using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public sealed class EntryHandoffTests
{
    // Local planevent positions, used as regression data only.
    [Theory]
    [InlineData(1u, 180.6394f, 8.928087f, -40.51984f)]
    [InlineData(2u, -10.25325f, 2.67482f, -606.4199f)]
    [InlineData(3u, 671.9484f, -1.194982f, -120.289f)]
    [InlineData(4u, 423.5112f, 89.46938f, -776.147f)]
    public void Switch_from_vendor_and_turn_before_opening_an_entrance(uint area, float x, float y, float z)
    {
        Assert.True(EntranceRoute.TryGet(area, out var route));
        Vector3 v = new(x, y, z);
        var n = route.Origin;
        var pos = n + Vector3.Normalize(v - n) * 2.5f;
        var facing = MathF.Atan2(v.X - pos.X, v.Z - pos.Z);
        float? angle = EntranceNpcRetry.Angle(pos, n, facing);
        Assert.InRange(angle.Value, 179.9f, 180f);
        var s = new EntranceNpcRetry();
        Assert.Equal(EntranceContact.Align, s.Next(7, 0, 2.5f, false, angle, true));
        Assert.Equal(EntranceContact.Wait, s.Next(7, 100, 2.5f, true, 0, true));
        Assert.Equal(EntranceContact.Interact, s.Next(7, 200, 2.5f, true, 0, true));
        s.Sent(7, 200);
        s.ClearAttempts();
        Assert.Equal(0, s.TotalAttempts);
        Assert.Equal(EntranceContact.Interact, s.Next(7, 300, 2.5f, true, 5, true));
        Assert.Equal(EntranceContact.Align, s.Next(7, 400, 2.5f, true, angle, true));
    }

    [Theory]
    [InlineData(true, 2.5f, true)]
    [InlineData(false, 2.5f, true)]
    [InlineData(true, 4.7f, true)]
    [InlineData(true, 2.5f, false)]
    [InlineData(false, 4f, false)]
    public void An_unanswered_contact_has_one_ground_recovery_and_a_bounded_reply_window(bool selected, float dist, bool auto)
    {
        var s = new EntranceNpcRetry();
        int walks = 0, attempts = 0;
        long last = 0;
        for (long now = 0; now < 60_000; now += 100)
        {
            var step = s.Next(9, now, dist, selected, 0, auto);
            if (step == EntranceContact.Walk) { walks++; s.Finish(); }
            if (step == EntranceContact.Interact || step == EntranceContact.SelectionMiss)
            {
                Assert.Equal(selected, step == EntranceContact.Interact);
                Assert.True(attempts == 0 || now - last >= 1000);
                s.Sent(9, now);
                attempts++;
                last = now;
            }
            if (step == EntranceContact.Exhausted)
            {
                Assert.True(now - last >= 5000);
                Assert.Equal(auto ? 1 : 0, walks);
                Assert.Equal(6, attempts);
                return;
            }
        }
        Assert.Fail("unbounded entrance contact");
    }

    [Fact]
    public void Actor_change_and_late_window_invalidate_turn_and_attempts()
    {
        var s = new EntranceNpcRetry();
        Assert.Equal(EntranceContact.Align, s.Next(77, 0, 2, false, 170, true));
        Assert.Equal(EntranceContact.Align, s.Next(78, 250, 2, false, 170, true));
        Assert.Equal(EntranceContact.Wait, s.Next(78, 300, 2, true, 2, true));
        Assert.Equal(EntranceContact.SelectionMiss, s.Next(78, 500, 2, false, 2, true));
        for (int i = 0; i < 6; i++) s.Sent(78, 500 + i * 1000);
        Assert.Equal(EntranceContact.Wait, s.Next(78, 9900, 2, true, 1, true));
        s.ClearAttempts();
        Assert.Equal(EntranceContact.Align, s.Next(78, 11500, 2, false, 70, true));
        Assert.Equal(0, s.TotalAttempts);
        Assert.Equal(EntranceContact.Wait, s.Next(0, 11800, 2, true, 1, true));
        Assert.Equal(EntranceContact.Wait, s.Next(78, 11800, float.NaN, true, 1, true));
        Assert.Equal(EntranceContact.Wait, s.Next(78, 11800, 5.401f, true, 1, true));
        Assert.True(EntranceNpcRetry.Angle(Vector3.Zero, -Vector3.UnitZ, -MathF.PI) < .001f);
        Assert.Null(EntranceNpcRetry.Angle(Vector3.Zero, -Vector3.UnitZ, float.NaN));
    }

    [Theory]
    [InlineData(1u, 2.6760628f)]
    [InlineData(2u, 2.50f)]
    [InlineData(3u, 2.75f)]
    [InlineData(4u, 1.97f)]
    public void Facing_actor_offscreen_gets_a_bounded_camera_turn_then_one_mesh_attempt(uint dungeon, float distance)
    {
        Assert.True(EntranceRoute.TryGet(dungeon, out var r));
        var view = new NpcViewTarget();
        var s = new EntranceNpcRetry();
        Assert.Equal(EntranceContact.Align, s.Next(10, 0, distance, true, 1, true, false));
        view.Aim(10, r.Npc, r.Zone, 0);
        Assert.True(view.Matches(10, r.Npc, r.Zone, 300));
        Assert.False(view.Matches(10, r.Npc, r.Zone+1, 300));
        Assert.False(view.Matches(11, r.Npc, r.Zone, 300));
        Assert.False(view.Matches(10, r.Npc+1, r.Zone, 300));
        Assert.Equal(EntranceContact.Wait, s.Next(10, 300, distance, true, 1, true, false));
        Assert.Equal(EntranceContact.Interact, s.Next(10, 400, distance, true, 1, true, true));
        view.Clear();
        Assert.False(view.Matches(10, r.Npc, r.Zone, 450));
        int walks = 0, sends = 0;
        for (long t=400; t<300000; t+=100)
        {
            var step=s.Next(10,t,distance,true,1,true,false);
            if (step == EntranceContact.Interact) { s.Sent(10,t); sends++; }
            if (step == EntranceContact.Walk) { s.Finish(); walks++; }
            if (step == EntranceContact.Exhausted) break;
        }
        Assert.Equal(6,sends);
        Assert.Equal(1,walks);
        view.Aim(10,r.Npc,r.Zone,600);
        Assert.False(view.Matches(10,r.Npc,r.Zone,1500));
        s.ClearAttempts();
        Assert.Equal(0,s.TotalAttempts);
    }


    [Theory]
    [InlineData(true,200)]
    [InlineData(false,900)]
    [InlineData(null,200)]
    public void Selecting_the_actor_is_not_proof_of_turning(bool? screen,int originalSendAt)
    {
        var r=new EntranceNpcRetry();
        Assert.Equal(EntranceContact.Align,r.Next(1,0,2.5f,true,179,true,screen));
        Assert.NotEqual(EntranceContact.Interact,r.Next(1,originalSendAt,2.5f,true,179,true,screen));
        Assert.False(NpcViewTarget.Ready(true,179,screen,2000,2000));
        Assert.False(NpcViewTarget.Ready(true,null,screen,2000,2000));
        Assert.False(NpcViewTarget.Ready(true,float.NaN,screen,2000,2000));
        Assert.False(NpcViewTarget.Ready(false,0,screen,2000,2000));
        Assert.False(NpcViewTarget.Ready(true,0,screen,2000,10));
        Assert.True(NpcViewTarget.Ready(true,1,screen,2000,200));
    }

    [Fact]
    public void Rebound_is_corrected_before_the_next_native_click_and_failure_is_bounded()
    {
        var r=new EntranceNpcRetry();
        Assert.Equal(EntranceContact.Align,r.Next(1,0,2,true,175,true,true));
        Assert.Equal(EntranceContact.Align,r.Next(1,200,2,true,175,true,true));
        Assert.Equal(EntranceContact.Interact,r.Next(1,420,2,true,5,true,true));
        var stuck=new EntranceNpcRetry();
        int walks=0;
        for(long t=0;t<30000;t+=50)
        {
            var step=stuck.Next(777,t,2.5f,true,179,true,true);
            Assert.NotEqual(EntranceContact.Interact,step);
            if(step==EntranceContact.FacingMiss)stuck.Sent(777,t);
            if(step==EntranceContact.Walk){stuck.Finish();walks++;}
            if(step==EntranceContact.Exhausted)
            {
                Assert.Equal(6,stuck.TotalAttempts);
                Assert.Equal(1,walks);
                return;
            }
        }
        Assert.Fail("Facing retries did not stop");
    }


    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Verified_arrival_cannot_skip_facing_after_a_vendor_or_a_target_switch(uint area)
    {
        Assert.True(EntranceRoute.TryGet(area,out var route));
        Vector3 player=route.Origin-new Vector3(0,0,2.5f);
        var error=EntranceNpcRetry.Angle(player,route.Origin,MathF.PI);
        Assert.False(NpcViewTarget.Ready(true,error,true,2500,1600));
        Assert.False(NpcViewTarget.Ready(false,0,true,2500,1600));
        Assert.True(NpcViewTarget.Ready(true,0,true,2500,1600));
        Assert.False(NpcViewTarget.Ready(true,0,false,200,200));
        var r=new EntranceNpcRetry();
        Assert.Equal(EntranceContact.Align,r.Next(25,0,2.5f,false,error,false));
        Assert.Equal(EntranceContact.Wait,r.Next(25,100,2.5f,true,1,false));
        Assert.Equal(EntranceContact.Align,r.Next(25,220,2.5f,true,error,false));
        Assert.Equal(EntranceContact.Wait,r.Next(25,240,2.5f,true,2,false));
        Assert.Equal(EntranceContact.Interact,r.Next(25,430,2.5f,true,2,false));
    }


    [Theory, InlineData(1u), InlineData(2u), InlineData(3u), InlineData(4u)]
    public void Offscreen_reset_after_turn_does_not_restart_camera_budget(uint dungeon)
    {
        Assert.True(EntranceRoute.TryGet(dungeon,out var route));
        var view=new NpcViewTarget();
        const ulong actor=4302364366;
        // TW HoH 09:57:38.933, 39.974, 41.007. Each camera lease has ended before the next tick.
        Assert.Equal(EntranceContact.Align,view.AlignForInteraction(actor,route.Npc,route.Zone,"reset",0,false,.0024f,true));
        Assert.False(view.CameraActive(901));
        Assert.Equal(EntranceContact.Align,view.AlignForInteraction(actor,route.Npc,route.Zone,"reset",1041,true,179.998f,true));
        Assert.False(view.CameraActive(1942));
        Assert.Equal(EntranceContact.Interact,view.AlignForInteraction(actor,route.Npc,route.Zone,"reset",2074,true,0,false));
        Assert.Equal(EntranceContact.Align,view.AlignForInteraction(actor,route.Npc,route.Zone,"reset",3094,true,0,false));
        Assert.Equal(EntranceContact.Align,view.AlignForInteraction(actor+1,route.Npc,route.Zone,"reset",4150,true,0,false));
        Assert.Equal(EntranceContact.Align,view.AlignForInteraction(actor+1,route.Npc,route.Zone,"exchange",5250,true,0,false));
        Assert.Equal(EntranceContact.Align,view.AlignForInteraction(actor+1,route.Npc,route.Zone,"exchange",6350,false,0,false));
        Assert.Equal(EntranceContact.Wait,view.AlignForInteraction(actor+1,route.Npc,route.Zone,"exchange",6410,true,0,true));
        Assert.Equal(EntranceContact.Align,view.AlignForInteraction(actor+1,route.Npc,route.Zone,"exchange",7560,true,170,false));
        view.Clear();
        Assert.Equal(EntranceContact.Align,view.AlignForInteraction(actor+1,route.Npc,route.Zone,"exchange",8600,true,0,false));
    }

}
