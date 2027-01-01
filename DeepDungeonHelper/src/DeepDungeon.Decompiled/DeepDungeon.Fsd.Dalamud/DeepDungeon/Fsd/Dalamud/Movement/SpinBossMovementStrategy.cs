using System;
using System.Diagnostics;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Movement;

internal sealed class SpinBossMovementStrategy(SpinningMob spin) : IBossMovementStrategy
{
	private static readonly TimeSpan UserCancelCooldown = TimeSpan.FromSeconds(2L);

	private DateTime _resumeAfterUtc;

	private bool _hadOwnership;
#if DDH_TW
    internal readonly TwOrbit AutomaticOrbit=new();
#endif

	private bool _speedPauseLease;

	private DateTime _speedPauseReleaseAtUtc;

	public string Name => "spin";

	public bool SuppressCombatItems => true;

	public bool RequestsNorthCamera { get; private set; }

	public void Start()
	{
		_resumeAfterUtc = DateTime.MinValue;
	}

	public unsafe string Update(InstanceContentDeepDungeon* dungeon)
	{
		long timestamp = Stopwatch.GetTimestamp();
		SpinningMob.RecordOrbitTiming(timestamp, 0L);
		try
		{
			return UpdateCore(dungeon);
		}
		finally
		{
			SpinningMob.RecordOrbitTiming(timestamp, Stopwatch.GetTimestamp());
		}
	}

	private unsafe string UpdateCore(InstanceContentDeepDungeon* dungeon)
	{
		RequestsNorthCamera = false;
		bool orbitRequested = spin.IsActive;
		if (orbitRequested)
		{
			if (!_speedPauseLease)
			{
				_speedPauseLease = true;
				BossKiteSpeedPauseBridge.Acquire(BossKiteSpeedPauseBridge.KiteLease);
			}
			_speedPauseReleaseAtUtc = DateTime.UtcNow.AddMilliseconds(650);
		}
		else if (_speedPauseLease && DateTime.UtcNow >= _speedPauseReleaseAtUtc)
		{
			_speedPauseLease = false;
			BossKiteSpeedPauseBridge.Release(BossKiteSpeedPauseBridge.KiteLease);
		}
		if (Service.LocalPlayer is { IsDead: true })
		{
			ReleaseSpeedPause();
		}
		if (_hadOwnership && !spin.IsOwnedBy(this))
		{
			_hadOwnership = false;
			if (spin.WasCancelledByUser)
			{
				_resumeAfterUtc = DateTime.UtcNow + UserCancelCooldown;
			}
		}
		if (spin.IsActive && !spin.IsOwnedBy(this))
		{
			return "Boss floor - yielding to manual spin";
		}
		if (UserMovementInput.IsActive)
		{
			spin.StopOwned(this);
			_hadOwnership = false;
			_resumeAfterUtc = DateTime.UtcNow + UserCancelCooldown;
		}
		if (DateTime.UtcNow < _resumeAfterUtc)
		{
			return "Boss floor - yielding to player input";
		}
		if (!spin.IsOwnedBy(this))
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer == null || localPlayer.IsDead)
			{
				ReleaseSpeedPause();
				return "Boss floor - waiting for player";
			}
			IBattleChara battleChara = FindBoss(localPlayer.Position);
			if (battleChara == null || !spin.StartOwned(battleChara, this))
			{
				return "Boss floor - waiting for spin target";
			}
			_hadOwnership = true;
		}
		if (spin.TryUpdateOwned(this))
		{
			RequestsNorthCamera = true;
			return "Boss floor - approach and orbit active";
		}
		if (spin.WasCancelledByUser)
		{
			_hadOwnership = false;
			_resumeAfterUtc = DateTime.UtcNow + UserCancelCooldown;
			return "Boss floor - yielding to player input";
		}
		return "Boss floor - orbit waiting for movement control";
	}

	public void Stop()
	{
		spin.StopOwned(this);
		_hadOwnership = false;
		RequestsNorthCamera = false;
		ReleaseSpeedPause();
	}

	private void ReleaseSpeedPause()
	{
		if (_speedPauseLease)
		{
			_speedPauseLease = false;
			BossKiteSpeedPauseBridge.Release(BossKiteSpeedPauseBridge.KiteLease);
		}
		_speedPauseReleaseAtUtc = default;
	}

	private static IBattleChara? FindBoss(Vector3 playerPosition)
	{
		IBattleChara battleChara = null;
		uint num = 0u;
		float num2 = 6400f;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleChara battleChara2 && gameObject.ObjectKind == ObjectKind.BattleNpc && gameObject.SubKind == 5 && !gameObject.IsDead && gameObject.IsTargetable && battleChara2.StatusFlags.HasFlag(StatusFlags.Hostile))
			{
				float num3 = gameObject.Position.X - playerPosition.X;
				float num4 = gameObject.Position.Z - playerPosition.Z;
				float num5 = num3 * num3 + num4 * num4;
				if (!(num5 > 6400f) && (battleChara == null || battleChara2.MaxHp > num || (battleChara2.MaxHp == num && num5 < num2)))
				{
					battleChara = battleChara2;
					num = battleChara2.MaxHp;
					num2 = num5;
				}
			}
		}
		return battleChara;
	}
}
