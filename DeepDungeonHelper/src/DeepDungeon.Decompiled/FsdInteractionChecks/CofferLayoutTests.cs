#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud;
using Xunit;

namespace FsdInteractionChecks;

public sealed class CofferLayoutTests
{
    [Theory]
    [InlineData(14f,20f,8f,4f)]
    [InlineData(16f,24f,8f,4f)]
    [InlineData(21f,31f,10f,6f)]
    [InlineData(26.25f,38.75f,13.5f,7.25f)]
    public void Visible_cells_fit_every_translation_and_fractional_scale(float em,float frame,float spacing,float inner)
    {
        foreach(var labels in new[]{
            (Gold:5*em,Silver:5*em,Bronze:5*em),
            (Gold:4.4f*em,Silver:4.96f*em,Bronze:5.71f*em),
            (Gold:6.1f*em,Silver:5*em,Bronze:4.5f*em),
            (Gold:4.75f*em,Silver:6.86f*em,Bronze:5.8f*em)})
        {
            float longest=Math.Max(labels.Gold,Math.Max(labels.Silver,labels.Bronze));
            float cell=longest+2*frame+spacing+inner;
            int last=1;
            for(float available=MathF.Ceiling(cell)+2;available<=cell*4;available+=.5f)
            {
                int columns=FsdEngine.CofferColumns(available,frame,spacing,inner,labels.Gold,labels.Silver,labels.Bronze);
                Assert.InRange(columns,last,3);
                float stride=(available+spacing)/columns;
                Assert.True((columns-1)*stride+cell<=available);
                if(columns>1) Assert.True(stride>=cell+spacing);
                last=columns;
            }
            Assert.Equal(3,last);
        }
    }

    [Theory]
    [InlineData(680,178,28,3)]
    [InlineData(780,178,28,3)]
    [InlineData(600,26,28,3)]
    [InlineData(500,27,28,3)]
    [InlineData(400,120,28,1)]
    [InlineData(510,120,28,2)]
    public void Resizing_uses_only_the_active_content_region(float window,float left,float right,int expected)
    {
        float available=window-left-right;
        int columns=FsdEngine.CofferColumns(available,24,8,4,80,80,80);
        Assert.Equal(expected,columns);
        for(int i=0;i<3;i++)
        {
            float x=left+(i%columns)*((available+8)/columns);
            Assert.InRange(x+140,left,window-right);
        }
    }

    [Fact]
    public void More_space_is_required_for_each_gap_and_large_step_buttons()
    {
        Assert.Equal(1,GuideTheme.FitThreeColumns(291.9f,140,8));
        Assert.Equal(2,GuideTheme.FitThreeColumns(292,140,8));
        Assert.Equal(2,GuideTheme.FitThreeColumns(441.99f,140,8));
        Assert.Equal(3,GuideTheme.FitThreeColumns(442,140,8));
        Assert.Equal(1,GuideTheme.FitThreeColumns(30,160,8));
        Assert.Equal(2,GuideTheme.FitThreeColumns(470,160,8));
    }
}
