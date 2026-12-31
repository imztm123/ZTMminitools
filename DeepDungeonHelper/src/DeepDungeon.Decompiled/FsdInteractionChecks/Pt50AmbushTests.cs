using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Pt50AmbushTests
{
    private static readonly DateTime Now=DateTime.UnixEpoch;
    private static EncounterPlanningSnapshot Scene(int left)
    {
        var c=new EncounterChaser(1,default,default,5,left==4?0:5,5,left,Now.AddSeconds(3),2.1);
        return new EncounterPlanningSnapshot(1285,81,0x4872,Now,default,5.67f,false,false,
            default,new ArenaBoundsCircle(17),[],[],[],[c]){ChasingHazards=[c]};
    }

    [Theory]
    [InlineData(4)]
    [InlineData(3)]
    [InlineData(2)]
    [InlineData(1)]
    public void Correct_the_damage_radius_only_and_only_once(int left)
    {
        var s=Scene(left);
        var next=Pt50AmbushRadius.Apply(4,50,s);
        var expected=s.Chasers[0] with {Radius=6};
        Assert.Equal(expected,Assert.Single(next.Chasers));
        Assert.Equal(expected,Assert.Single(next.ChasingHazards));
        Assert.Equal(5f,s.Chasers[0].Radius);
        Assert.Same(s.Hazards,next.Hazards);
        Assert.Same(s.Arena,next.Arena);
        Assert.Same(s.Knockbacks,next.Knockbacks);
        Assert.Same(next,Pt50AmbushRadius.Apply(4,50,next));
    }

    [Fact]
    public void Low_speed_margin_does_not_leave_an_unsafe_gap_inside_six_metres()
    {
        var s=Scene(4);
        int Violations(EncounterPlanningSnapshot snap,float distance)
        {
            Vector2 p=new(distance,0);
            var req=new EncounterRouteRequest(snap,Now,1,p,p,0,2,default);
            return EncounterCandidateValidator.Evaluate(req,[new(p,0),new(p,3.1)],3.1).Violations;
        }
        Assert.Equal(0,Violations(s,5.95f));
        var updated=Pt50AmbushRadius.Apply(4,50,s);
        Assert.Equal(1,Violations(updated,5.95f));
        Assert.Equal(0,Violations(updated,7.2f));
    }

    [Fact]
    public void Leave_other_mechanics_and_unexpected_modules_untouched()
    {
        var original=Scene(3);
        Assert.Same(original,Pt50AmbushRadius.Apply(2,50,original));
        Assert.Same(original,Pt50AmbushRadius.Apply(4,30,original));
        foreach(var scene in new[]{original with {BossDead=true},original with {Territory=1283},
            original with {BossOID=0x4609},original with {EncounterId=0}})
            Assert.Same(scene,Pt50AmbushRadius.Apply(4,50,scene));
        var c=original.Chasers[0];
        foreach(var other in new[]{c with {Radius=6},c with {StepDistance=6},c with {Interval=2},
            c with {Remaining=5},c with {TargetId=0},c with {NextStepDistance=3.5f}})
        {
            var s=original with {Chasers=[other],ChasingHazards=[other]};
            Assert.Same(s,Pt50AmbushRadius.Apply(4,50,s));
        }
    }
}
