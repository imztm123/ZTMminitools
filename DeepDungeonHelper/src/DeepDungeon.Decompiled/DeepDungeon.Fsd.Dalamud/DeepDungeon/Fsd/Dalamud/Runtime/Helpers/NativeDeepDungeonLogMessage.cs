namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

public readonly record struct NativeDeepDungeonLogMessage(uint Id, uint Value1, uint Value2, byte ParameterCount)
{
    public uint Value3 { get; init; }
    public System.ReadOnlyMemory<byte> StringBytes { get; init; }
    public bool HasString { get; init; }
    public long Sequence { get; init; }
}
