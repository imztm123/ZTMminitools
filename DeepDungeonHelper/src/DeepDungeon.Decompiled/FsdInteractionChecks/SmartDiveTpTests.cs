using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.SmartDiveTp;
using Xunit;

namespace FsdInteractionChecks;

public sealed class SmartDiveTpTests
{
#if DDH_TW
    // FsdCommandRouting and FsdApplication both exclude this command on API 13.
    [Theory]
    [InlineData("smart-tp x=12.5 y=-3.25 z=44.75 force=true")]
    [InlineData("smart-tp status")]
    [InlineData("smart-tp enabled=true")]
    public void CommandParser_RejectsUnavailableTwCommand(string command)
    {
        Assert.False(FsdCommandParser.TryParse(command, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
#else
    [Fact]
    public void CommandParser_AcceptsSmartTpCoordinateOptions()
    {
        bool parsed = FsdCommandParser.TryParse(
            "smart-tp x=12.5 y=-3.25 z=44.75 force=true",
            out FsdCommandInvocation invocation,
            out string error);

        Assert.True(parsed, error);
        Assert.Equal("smart-tp", invocation.Operation);
        Assert.Equal(new[] { "smart-tp", "x=12.5", "y=-3.25", "z=44.75", "force=true" }, invocation.Arguments);
    }

    [Fact]
    public void CommandParser_AcceptsSmartTpStatusAndEnabled()
    {
        Assert.True(FsdCommandParser.TryParse("smart-tp status", out FsdCommandInvocation status, out _));
        Assert.Equal(new[] { "smart-tp", "status" }, status.Arguments);

        Assert.True(FsdCommandParser.TryParse("smart-tp enabled=true", out FsdCommandInvocation enabled, out _));
        Assert.Equal(new[] { "smart-tp", "enabled=true" }, enabled.Arguments);
    }

#endif
    [Fact]
    public void Policy_PreservesXtpGeometryThresholdsAndOverworldFallback()
    {
        Assert.Equal(
            SmartDiveDecisionReason.Disabled,
            SmartDiveTpPolicy.Decide(new SmartDiveDecisionInput(false, Vector3.Zero, new Vector3(40f, 0f, 0f))).Reason);

        Assert.Equal(
            SmartDiveDecisionReason.VerticalOnly,
            SmartDiveTpPolicy.Decide(new SmartDiveDecisionInput(true, Vector3.Zero, new Vector3(1.9f, 10f, 1.9f))).Reason);

        Assert.Equal(
            SmartDiveDecisionReason.TooClose,
            SmartDiveTpPolicy.Decide(new SmartDiveDecisionInput(true, Vector3.Zero, new Vector3(2f, 0f, 1.9f))).Reason);

        Assert.True(
            SmartDiveTpPolicy.Decide(new SmartDiveDecisionInput(true, Vector3.Zero, new Vector3(2f, 0f, 2f))).UseDivePacket);
        Assert.True(
            SmartDiveTpPolicy.Decide(new SmartDiveDecisionInput(true, Vector3.Zero, new Vector3(40f, 0f, 0f))).UseDivePacket);
    }

    [Fact]
    public void Packets_MatchXtpDiveLayouts()
    {
        Vector3 target = new Vector3(12.5f, -3.25f, 44.75f);
        byte[] tp = SmartDiveTpPackets.BuildDiveTpPacket(0x12345678, target, 0f, mounted: true);
        Assert.Equal(80, tp.Length);
        Assert.Equal(0x12345678, BitConverter.ToInt32(tp, 0));
        Assert.Equal(48, tp[8]);
        Assert.Equal(95, tp[32]);
        Assert.Equal(2, tp[33]);
        Assert.Equal(SmartDiveTpPackets.QuantizeRotation(0f), BitConverter.ToUInt32(tp, 36));
        Assert.Equal(1u, BitConverter.ToUInt32(tp, 40));
        Assert.Equal(target.X, BitConverter.ToSingle(tp, 52));
        Assert.Equal(target.Y, BitConverter.ToSingle(tp, 56));
        Assert.Equal(target.Z, BitConverter.ToSingle(tp, 60));

        byte[] diving = SmartDiveTpPackets.BuildDiveStartPacket(0x01020304, target, 1.25f);
        Assert.Equal(48, diving.Length);
        Assert.Equal(0x01020304, BitConverter.ToInt32(diving, 0));
        Assert.Equal(48u, BitConverter.ToUInt32(diving, 8));
        Assert.Equal(1.25f, BitConverter.ToSingle(diving, 32));
        Assert.Equal(target.X, BitConverter.ToSingle(diving, 36));
        Assert.Equal(target.Y, BitConverter.ToSingle(diving, 40));
        Assert.Equal(target.Z, BitConverter.ToSingle(diving, 44));
    }

    [Fact]
    public void Signatures_AreStableXtpValues()
    {
        Assert.Equal(
            "C7 44 24 ?? ?? ?? ?? ?? 48 C7 44 24 ?? ?? ?? ?? ?? E8 ?? ?? ?? ?? B0",
            SmartDiveTpSignatures.DiveStart);
        Assert.Equal(
            "C7 44 24 ?? ?? ?? ?? ?? 48 C7 44 24 ?? 30 00 00 00 89 6C 24 ?? 89 74 24 ?? 89 7C 24 ?? 89 44 24 ?? E8",
            SmartDiveTpSignatures.DiveEnd);
        Assert.Equal(
            "4C 8D 35 ?? ?? ?? ?? 48 8B 09 48 8B F2 BF 01 00 00 00",
            SmartDiveTpSignatures.FlyDive);
    }
}
