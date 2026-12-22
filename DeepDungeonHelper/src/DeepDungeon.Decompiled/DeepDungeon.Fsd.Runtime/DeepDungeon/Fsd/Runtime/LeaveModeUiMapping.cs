namespace DeepDungeon.Fsd.Runtime;

public static class LeaveModeUiMapping
{
	public static LeaveMode FromUiIndex(int modeIdx)
	{
		return modeIdx switch
		{
			0 => LeaveMode.AfterFinishDungeon, 
			1 => LeaveMode.AfterHoard, 
			2 => LeaveMode.Immediate, 
			3 => LeaveMode.OnBossFloorEntry, 
			4 => LeaveMode.AfterNMinutes, 
			_ => LeaveMode.AfterFinishDungeon, 
		};
	}

	public static int ToUiIndex(LeaveMode leaveMode)
	{
		return leaveMode switch
		{
			LeaveMode.AfterFinishDungeon => 0, 
			LeaveMode.AfterHoard => 1, 
			LeaveMode.Immediate => 2, 
			LeaveMode.OnBossFloorEntry => 3, 
			LeaveMode.AfterNMinutes => 4, 
			_ => 0, 
		};
	}
}
