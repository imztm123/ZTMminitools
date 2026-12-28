using System.Collections.Generic;

namespace DeepDungeon.Fsd.Runtime;

public class MovementOptions
{
	public bool AutoSprint { get; set; }

	public bool AntiKnockback { get; set; }

	public bool MovementSpeedEnabled { get; set; }

	public bool ForceMovementEnabled { get; set; }

	private float _movementSpeedIncrease = 0.70f;

	public float MovementSpeedIncrease
	{
		get
		{
			return _movementSpeedIncrease;
		}
		set
		{
			_movementSpeedIncrease = FsdSettings.NormalizeMovementSpeedIncrease(value);
		}
	}

	private List<uint> _autoSprintCustomSkipStatusIds = new List<uint>();

	public List<uint> AutoSprintCustomSkipStatusIds
	{
		get
		{
			return _autoSprintCustomSkipStatusIds;
		}
		set
		{
			_autoSprintCustomSkipStatusIds = AutoSprintSkipStatuses.NormalizeCustom(value);
		}
	}

    internal MovementOptions Snapshot() => new()
    {
        AutoSprint = AutoSprint, AntiKnockback = AntiKnockback, ForceMovementEnabled = ForceMovementEnabled,
        MovementSpeedEnabled = MovementSpeedEnabled, MovementSpeedIncrease = MovementSpeedIncrease,
        AutoSprintCustomSkipStatusIds = new(AutoSprintCustomSkipStatusIds)
    };
}
