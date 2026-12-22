namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class HoardRateMath
{
	internal static double RemainingPointProbability(double pFloor, double q, double eliminated)
	{
		double num = 1.0 - eliminated;
		if (!(num > 0.0))
		{
			return 0.0;
		}
		return pFloor * q / num;
	}

	internal static double? ObservedHoardRate(int collected, double elapsedSeconds)
	{
		if (collected <= 0 || !(elapsedSeconds > 0.0))
		{
			return null;
		}
		return (double)collected / elapsedSeconds;
	}
}
