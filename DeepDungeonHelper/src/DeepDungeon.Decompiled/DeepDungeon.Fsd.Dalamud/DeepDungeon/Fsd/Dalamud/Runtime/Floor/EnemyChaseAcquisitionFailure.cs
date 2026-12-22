namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum EnemyChaseAcquisitionFailure
{
	None,
	TopologyUnavailable,
	PlayerRoomUnavailable,
	TargetRoomUnavailable,
	TargetRoomUnreachable,
	Excluded,
	NoObservedHostile,
	AttackableWithoutRoomIndex
}
