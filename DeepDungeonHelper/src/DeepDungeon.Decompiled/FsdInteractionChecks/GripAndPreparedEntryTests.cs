using System.Numerics;
using System.Runtime.CompilerServices;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public sealed class GripAndPreparedEntryTests
{
    [Theory]
    [InlineData(1u, "聚魔柄", "Forge an aetherpool grip.")]
    [InlineData(2u, "天之聚魔柄", "Forge an empyrean aetherpool grip.")]
    [InlineData(3u, "正统聚魔柄", "Synthesize an Orthos aetherpool grip.")]
    [InlineData(4u, "光耀聚魔柄", "Forge an illumed aetherpool grip.")]
    public void Accept_only_unique_exact_recipe_regardless_of_position(uint area,string name,string english)
    {
        var vendor=GripVendor.For(area)!.Value;
        foreach(bool en in new[]{false,true})
        {
            string recipe=en?english:"制作「"+name+"」";
            for(int i=0;i<=5;i++)
            {
                var labels=new List<string>{"道具交换","交换光耀圣典","将聚魔装备带出迷宫","听取说明","取消"};
                labels.Insert(i,recipe);
                Assert.Equal(i,vendor.FindMenuIndex(labels,en));
                Assert.False(vendor.MatchesMenu(labels,!en));
                Assert.True(GripMenuIdentity.MayClose(true,i,labels,null));
                Assert.False(GripMenuIdentity.MayClose(false,i,labels,null));
                labels.Add(recipe);
                Assert.Equal(-1,vendor.FindMenuIndex(labels,en));
            }
            Assert.False(vendor.MatchesMenu([recipe+" x2"],en));
        }
    }

    [Fact]
    public void Pilgrim_40_optional_exchange_missing_retains_budget_and_can_close_without_buying()
    {
        var vendor=GripVendor.For(4)!.Value;
        var batch=new GripBatch(new(77,76),50,3);
        string[] full=["道具交换","交换光耀圣典","将聚魔装备带出迷宫","制作光耀聚魔柄","听取说明","取消"];
        Assert.Equal(3,vendor.FindMenuIndex(full));
        var shortMenu=full.Where(x=>x!="交换光耀圣典").ToArray();
        Assert.Equal(2,vendor.FindMenuIndex(shortMenu));
        var locked=shortMenu.Where(x=>x!="制作光耀聚魔柄").ToArray();
        Assert.Equal(-1,vendor.FindMenuIndex(locked));
        Assert.True(GripMenuIdentity.MayClose(true,-1,locked,null));
        Assert.False(GripMenuIdentity.MayClose(false,-1,locked,null));
        Assert.False(GripMenuIdentity.MayClose(true,-1,["道具交换","出售","取消"],null));
        var cleanup=new GripDialogCleanup();
        Assert.True(cleanup.TryDispatch(GripDialogLayer.Menu,100,out _));
        Assert.Equal(GripCleanupStep.Wait,cleanup.Poll(500,6000,GripDialogLayer.None));
        Assert.Equal(GripCleanupStep.Return,cleanup.Poll(1000,6000,GripDialogLayer.None));
        Assert.False(batch.Pending);
        Assert.Equal(2,batch.Remaining(50));
        Assert.Equal(0,batch.Received);
        Assert.Equal(3,batch.ExpectedCount);
        Assert.False(vendor.MatchesPrompt(vendor.ExpectedPrompt(false).Replace("10","100")));
    }

    [Fact]
    public void Unknown_dialog_after_close_timeout_never_sets_error_and_resumes_when_clear()
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        var grip=new GripExchangeController();
        Assert.False(grip.WaitClear(ctx,6000));
        Assert.False(ctx.StatusIsError);
        Assert.True(grip.Active);
        Assert.False(grip.ResumeWhenClear(ctx,6500,GripDialogLayer.Prompt));
        Assert.False(grip.ResumeWhenClear(ctx,9000,GripDialogLayer.None));
        Assert.False(grip.ResumeWhenClear(ctx,9400,GripDialogLayer.Blocked));
        Assert.False(grip.ResumeWhenClear(ctx,9700,GripDialogLayer.None));
        Assert.True(grip.ResumeWhenClear(ctx,10200,GripDialogLayer.None));
        Assert.False(grip.ResumeWhenClear(ctx,11000,GripDialogLayer.None));
        Assert.False(ctx.StatusIsError);
        Assert.Equal(0,grip.Received);
    }

    [Fact]
    public void Vendor_localized_labels_only_authorize_cancel_and_require_matching_owner()
    {
        var words=new GripMenuIdentity("shop","gear","explain","cancel");
        string[] labels=["Shop","Gear","Cancel"];
        Assert.True(GripMenuIdentity.MayClose(true,-1,labels,words));
        Assert.False(GripMenuIdentity.MayClose(false,-1,labels,words));
        Assert.False(GripMenuIdentity.MayClose(true,-1,["Shop","Shop","Gear","Cancel"],words));
        Assert.False(GripMenuIdentity.MayClose(true,-1,["Cancel","Gear"],words));
        Assert.Equal(-1,GripVendor.For(1)!.Value.FindMenuIndex(labels,true));
    }

    [Theory]
    [InlineData(1u,FarmingMode.HoardDiscovery)]
    [InlineData(2u,FarmingMode.HoardDiscovery)]
    [InlineData(3u,FarmingMode.HoardDiscovery)]
    [InlineData(4u,FarmingMode.HoardDiscovery)]
    [InlineData(1u,FarmingMode.Aetherpool)]
    [InlineData(2u,FarmingMode.Aetherpool)]
    [InlineData(3u,FarmingMode.Aetherpool)]
    [InlineData(4u,FarmingMode.Aetherpool)]
    public void Reused_save_can_clear_previous_entry_before_navigation_and_verify_again(uint area,FarmingMode mode)
    {
        Assert.True(EntranceRoute.TryGet(area,out var r));
        var plan=new FarmingPlan(mode,SaveUse.Prepared,0,3,false,false,false,false,false){DungeonId=area};
        var pos=r.Origin+Vector3.UnitX;
        Assert.True(PreparedEntranceCleanup.Applies(plan,false,false,r.Zone,r,pos));
        Assert.False(PreparedEntranceCleanup.Applies(plan,true,false,r.Zone,r,pos));
        Assert.False(PreparedEntranceCleanup.Applies(plan,false,true,r.Zone,r,pos));
        Assert.False(PreparedEntranceCleanup.Applies(plan,false,false,r.Zone+1,r,pos));
        Assert.False(PreparedEntranceCleanup.Applies(plan,false,false,r.Zone,r,pos+Vector3.UnitY*25));
        Assert.False(PreparedEntranceCleanup.Applies(plan with{Mode=FarmingMode.Hoard},false,false,r.Zone,r,pos));
        Assert.False(PreparedEntranceCleanup.Applies(plan with{EmergencyTakeover=true},false,false,r.Zone,r,pos));
        for(int i=0;i<2;i++)
        {
            var state=new EntranceRouteState();
            var cleanup=new PreparedEntranceCleanup();
            EntranceStep Advance(long t,bool blocked)=>state.Next(t,r,r.Zone,true,false,blocked,false,false,pos,r.Origin,false,false);
            Assert.Equal(EntranceStep.Wait,Advance(0,true));
            Assert.True(PreparedEntranceCleanup.Owned(EntryUiKind.ReadSaves,false,true,true));
            Assert.False(cleanup.TryDispatch("DeepDungeonSaveData",21,42,0));
            Assert.False(cleanup.TryDispatch("DeepDungeonSaveData",21,42,249));
            Assert.True(cleanup.TryDispatch("DeepDungeonSaveData",21,42,250));
            Assert.False(cleanup.TryDispatch("DeepDungeonSaveData",21,42,300));
            Assert.Equal(EntranceStep.Verify,Advance(400,false));
            Assert.Equal(EntranceStep.Ready,Advance(800,false));
            Assert.False(state.IssuedCrystal);
        }
    }

    [Fact]
    public void Unknown_dialog_queue_wrong_save_list_and_changing_windows_are_never_accepted()
    {
        Assert.False(PreparedEntranceCleanup.Owned(EntryUiKind.ReadSaves,false,true,false));
        Assert.False(PreparedEntranceCleanup.Owned(EntryUiKind.Unknown,false,true,true));
        Assert.False(PreparedEntranceCleanup.Owned(EntryUiKind.DutyConfirmation,false,true,true));
        Assert.False(PreparedEntranceCleanup.Owned(EntryUiKind.EntranceMenu,true,true,true));
        Assert.False(PreparedEntranceCleanup.Owned(EntryUiKind.SoloConfirmation,false,false,false));
        var guard=new PreparedEntranceCleanup();
        Assert.False(guard.TryDispatch("DeepDungeonMenu",1,22,1));
        Assert.False(guard.TryDispatch("DeepDungeonMenu",1,33,400));
        Assert.False(guard.TryDispatch("DeepDungeonMenu",2,33,701));
        for(int i=0;i<8;i++)Assert.True(guard.TryDispatch("DeepDungeonMenu",2,33,1200+i*800));
        Assert.False(guard.TryDispatch("DeepDungeonMenu",2,33,9000));
    }
}
