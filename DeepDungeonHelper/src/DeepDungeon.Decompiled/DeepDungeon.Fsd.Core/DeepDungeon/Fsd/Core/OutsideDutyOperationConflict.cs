namespace DeepDungeon.Fsd.Core;

public enum OutsideDutyOperationConflict
{
	None,
	InvalidRequest,
	StartOrEnterActive,
	LeaveDutyActive,
	DeleteSaveActive,
	MultipleOperationsActive
}
