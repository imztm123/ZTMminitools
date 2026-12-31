using System;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class Pt50AmbushRadius
{
    // 43534, 43535 and 43536 have a six-metre damage radius. The five-metre
    // advance between hits is correct. Never change the shared mechanic module.
    internal static EncounterPlanningSnapshot Apply(uint dungeon,int floor,EncounterPlanningSnapshot s)
    {
        if (dungeon!=4 || floor!=50 || s is not {Territory:1285,BossOID:0x4872,
            EncounterId:not 0,BossDead:false}) return s;
        var all=Correct(s.Chasers);
        var adapted=Correct(s.ChasingHazards);
        return all==s.Chasers && adapted==s.ChasingHazards ? s :
            s with {Chasers=all,ChasingHazards=adapted};
    }

    private static EncounterChaser[] Correct(EncounterChaser[] source)
    {
        var result=source;
        for (int i=0;i<source.Length;i++)
        {
            var c=source[i];
            if (c is not {TargetId:not 0,Remaining:>=1 and <=4,Radius:5f,StepDistance:5f} ||
                c.NextStepDistance!=(c.Remaining==4?0:5) || !(Math.Abs(c.Interval-2.1)<.01)) continue;
            if (result==source) result=(EncounterChaser[])source.Clone();
            result[i]=c with { Radius=6f };
        }
        return result;
    }
}
