namespace DeepDungeon.Fsd.Core;

public readonly record struct Pt99TargetDecision(Pt99TargetKind Target, double HpDifference)
{
	public bool SuppressOutput
	{
		get
		{
			Pt99TargetKind target = Target;
			if (target == Pt99TargetKind.WaitForColor || (uint)(target - 4) <= 2u)
			{
				return true;
			}
			return false;
		}
	}
}
