using Xunit;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;

public class CompletedDutyExitTests
{
    private readonly CompletedDutyExitGuard guard = new();
    private static readonly ExitFacts Ready = new(false,true,false,false,false,ExitUiKind.None);
    private string Check(long time, ExitFacts facts) =>
        guard.WaitReason(facts, ExitUiPolicy.Decide(facts,false), time);

    [Fact]
    public void CombatAndTransitionRestartStability()
    {
        Assert.NotEmpty(Check(0, Ready with { InCombat=true }));
        Assert.NotEmpty(Check(241, Ready));
        Assert.NotEmpty(Check(574, Ready with { Ui=ExitUiKind.DutyConfirmation }));
        Assert.NotEmpty(Check(1600, Ready with { Transitioning=true }));
        Assert.NotEmpty(Check(1700, Ready));
        Assert.Empty(Check(3200, Ready));
    }

    [Fact]
    public void ConfirmationCanAdvanceOnlyToValidatedResult()
    {
        Check(0,Ready);
        guard.Attempted(ExitAction.ConfirmDutyExit,2000);
        var result = Ready with { Ui=ExitUiKind.Result };
        Assert.NotEmpty(Check(4999,result));
        Assert.Empty(Check(5000,result));
        Assert.True(CompletedDutyExitGuard.AdvancesToResult("ConfirmDutyExit",ExitUiPolicy.Decide(result,false)));
        Assert.False(CompletedDutyExitGuard.AdvancesToResult("ConfirmRestExit",ExitAction.LeaveResult));
        Assert.NotEmpty(Check(6000,Ready with { Ui=ExitUiKind.Unknown }));
        Assert.NotEmpty(Check(6000,Ready with { Ui=ExitUiKind.Incomplete }));
    }

    [Fact]
    public void LostConfirmationRetriesAndThenAllowsManualExit()
    {
        Check(0,Ready);
        for (int i=0;i<3;i++)
        {
            long t=2000+i*4000;
            Assert.Empty(Check(t,Ready));
            guard.Attempted(ExitAction.RequestDutyExit,t);
            Assert.Empty(Check(t+500,Ready with { Ui=ExitUiKind.DutyConfirmation }));
            guard.Attempted(ExitAction.ConfirmDutyExit,t+500);
            Assert.NotEmpty(Check(t+2000,Ready));
        }
        Assert.Contains("手动",Check(83000,Ready));
        var outside=Ready with { InDuty=false };
        Assert.Equal(ExitAction.Complete,ExitUiPolicy.Decide(outside,false));
    }

    [Fact]
    public void DiagnosticsThrottled()
    {
        Assert.True(guard.ShouldLog(0));
        Assert.False(guard.ShouldLog(4999));
        Assert.True(guard.ShouldLog(5000));
    }
}
