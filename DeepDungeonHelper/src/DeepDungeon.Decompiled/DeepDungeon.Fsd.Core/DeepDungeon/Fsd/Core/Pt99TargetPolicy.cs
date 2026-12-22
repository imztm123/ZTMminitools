namespace DeepDungeon.Fsd.Core;

public static class Pt99TargetPolicy
{
	public const uint GriefBaseId = 18666u;

	public const uint EaterBaseId = 18667u;

	public const uint MinionBaseId = 18668u;

	public const uint LightStatusId = 4560u;

	public const uint DarkStatusId = 4559u;

	public static Pt99TargetDecision Decide(bool light, bool dark, uint griefHp, uint griefMaxHp, uint eaterHp, uint eaterMaxHp, bool minionAvailable)
	{
		double num = ((griefMaxHp == 0 || eaterMaxHp == 0) ? 0.0 : (100.0 * (double)eaterHp / (double)eaterMaxHp - 100.0 * (double)griefHp / (double)griefMaxHp));
		if (minionAvailable)
		{
			return new Pt99TargetDecision(Pt99TargetKind.Minion, num);
		}
		if (griefMaxHp == 0 || eaterMaxHp == 0)
		{
			return new Pt99TargetDecision(Pt99TargetKind.WaitForBossState, num);
		}
		if (griefHp <= 1 && eaterHp <= 1)
		{
			return new Pt99TargetDecision(Pt99TargetKind.Finished, num);
		}
		if (!light && !dark)
		{
			return new Pt99TargetDecision((griefHp > 1) ? Pt99TargetKind.Grief : Pt99TargetKind.Eater, num);
		}
		if (light & dark)
		{
			return new Pt99TargetDecision(Pt99TargetKind.WaitForColor, num);
		}
		bool flag = (light ? (griefHp > 1) : (eaterHp > 1));
		bool flag2 = (light ? (num > 25.0) : (num < -25.0));
		return new Pt99TargetDecision((!flag | flag2) ? Pt99TargetKind.WaitForBalance : (light ? Pt99TargetKind.Grief : Pt99TargetKind.Eater), num);
	}
}
