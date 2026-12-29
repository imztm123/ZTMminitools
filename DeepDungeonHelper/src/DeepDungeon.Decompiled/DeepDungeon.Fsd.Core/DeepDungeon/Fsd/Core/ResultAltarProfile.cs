namespace DeepDungeon.Fsd.Core;

public readonly record struct ResultAltarProfile(uint BaseId, ResultAltarEvidence Evidence)
{
	public uint RewardItem => BaseId switch
	{
		ResultAltarPolicy.HohAltarBaseId => 23177, // 天之圣遗物
		ResultAltarPolicy.OrthosAltarBaseId => 38942, // 正统神典石
		ResultAltarPolicy.PtAltarBaseId => 46187, // 光耀圣典
		_ => 0
	};
}
