using System;
using System.Numerics;
using System.Runtime.InteropServices;
using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

internal static class CombatPositionNavigation
{
	private const float YOffsetEpsilon = 0.0001f;

	private static Func<float>? _yOffsetProvider;

    // A missing provider cannot be used as proof of reaching ground level.
    internal static float ObservedOffset => _yOffsetProvider?.Invoke() ?? float.NaN;

	internal static float CurrentYOffset
	{
		get
		{
			float num = _yOffsetProvider?.Invoke() ?? 0f;
			if (!float.IsFinite(num))
			{
				return 0f;
			}
			return num;
		}
	}

	[DllImport("kernel32.dll")]
	private unsafe static extern void AcquireSRWLockShared(nint* address);

	[DllImport("kernel32.dll")]
	private unsafe static extern void ReleaseSRWLockShared(nint* address);

	internal static void SetYOffsetProvider(Func<float>? provider)
	{
		_yOffsetProvider = provider;
	}

	internal static void ClearYOffsetProvider(Func<float>? provider)
	{
		if ((object)_yOffsetProvider == provider)
		{
			_yOffsetProvider = null;
		}
	}

	internal static bool HasYOffset(float yOffset)
	{
		if (float.IsFinite(yOffset))
		{
			return MathF.Abs(yOffset) > 0.0001f;
		}
		return false;
	}

	internal static Vector3 SightEndpoint(Vector3 position)
	{
		return position + new Vector3(0f, 2f, 0f);
	}

	public static CombatSight Sight(Vector3 from, Vector3 to, out Vector3 hitPoint)
	{
		return Sight(from, to, CurrentYOffset, out hitPoint);
	}

	internal static CombatSight Sight(Vector3 from, Vector3 to, float yOffset, out Vector3 hitPoint)
	{
		CombatSightSample combatSightSample = SampleSight(from, to, 0f, yOffset);
		if (combatSightSample.Normal == CombatSight.Blocked)
		{
			hitPoint = combatSightSample.NormalHit;
			return CombatSight.Blocked;
		}
		if (combatSightSample.HasOffset && combatSightSample.Offset == CombatSight.Blocked)
		{
			hitPoint = combatSightSample.OffsetHit;
			return CombatSight.Blocked;
		}
		hitPoint = default;
		if (!combatSightSample.Clear)
		{
			return CombatSight.Unknown;
		}
		return CombatSight.Clear;
	}

	internal unsafe static CombatSight SightBetween(Vector3 origin, Vector3 end, out Vector3 hitPoint, float clearance = 0f)
	{
		hitPoint = default;
		Framework* ptr = Framework.Instance();
		BGCollisionModule* ptr2 = ((ptr == null) ? null : ptr->BGCollisionModule);
		if (ptr2 == null || ptr2->ShuttingDown || ptr2->SceneManager == null || ptr2->SceneManager->NumScenes == 0 || !CombatPositionPolicy.IsFinite(origin) || !CombatPositionPolicy.IsFinite(end))
		{
			return CombatSight.Unknown;
		}
		Vector3 vector = end - origin;
		float num = vector.Length();
		if (!float.IsFinite(num))
		{
			return CombatSight.Unknown;
		}
		if (clearance > 0f)
		{
			Vector4 vector2 = new Vector4(origin, clearance);
			Vector3 vector3 = ((num > 0f) ? (vector / num) : Vector3.UnitY);
			RaycastMaterialFilter raycastMaterialFilter = new RaycastMaterialFilter
			{
				Mask = 16384uL,
				Value = 16384uL
			};
			RaycastParams raycastParams = new RaycastParams
			{
				Algorithm = 5,
				Origin = &vector2,
				Direction = &vector3,
				MaxDistance = &num,
				MaterialFilter = &raycastMaterialFilter
			};
			AcquireSRWLockShared(&ptr2->UpdateTaskLock);
			try
			{
				SceneManager* sceneManager = ptr2->SceneManager;
				if (ptr2->ShuttingDown || sceneManager == null || sceneManager->FirstScene == null || sceneManager->NumScenes == 0)
				{
					return CombatSight.Unknown;
				}
				RaycastHit raycastHit = default;
				NodeEnumerator<SceneWrapper> enumerator = sceneManager->Scenes.GetEnumerator();
				while (enumerator.MoveNext())
				{
					if (enumerator.Current->Raycast(&raycastHit, 1uL, &raycastParams))
					{
						hitPoint = raycastHit.Point;
						return CombatSight.Blocked;
					}
				}
				return CombatSight.Clear;
			}
			finally
			{
				ReleaseSRWLockShared(&ptr2->UpdateTaskLock);
			}
		}
		if (num < 0.001f)
		{
			return CombatSight.Clear;
		}
		bool flag = BGCollisionModule.RaycastMaterialFilter(origin, vector / num, out var hitInfo, num);
		if (flag)
		{
			hitPoint = hitInfo.Point;
		}
		if (!flag)
		{
			return CombatSight.Clear;
		}
		return CombatSight.Blocked;
	}

	public static CombatAttackCheck CheckAttack(Vector3 point, Vector3 target, float actionRange, float margin = 0f, float sightClearance = 0f)
	{
		return CheckAttack(point, target, actionRange, CurrentYOffset, margin, sightClearance);
	}

	internal static CombatAttackCheck CheckAttack(Vector3 point, Vector3 target, float actionRange, float yOffset, float margin = 0f, float sightClearance = 0f)
	{
		bool flag = HasYOffset(yOffset);
		if (!CombatPositionPolicy.WithinRange(point, target, actionRange, 0f, margin) || (flag && !CombatPositionPolicy.WithinRange(point, target, actionRange, yOffset, margin)))
		{
			return new CombatAttackCheck(InRange: false, CombatSight.Unknown, CombatSight.Unknown, default, default, flag);
		}
		CombatSightSample combatSightSample = SampleSight(point, target, sightClearance, yOffset);
		return new CombatAttackCheck(InRange: true, combatSightSample.Normal, combatSightSample.Offset, combatSightSample.NormalHit, combatSightSample.OffsetHit, flag);
	}

	internal static CombatSightSample SampleSight(Vector3 player, Vector3 target, float clearance = 0f)
	{
		return SampleSight(player, target, clearance, CurrentYOffset);
	}

	internal static CombatSightSample SampleSight(Vector3 player, Vector3 target, float clearance, float yOffset)
	{
		bool flag = HasYOffset(yOffset);
		Vector3 vector = SightEndpoint(player);
		Vector3 end = SightEndpoint(target);
		CombatSight combatSight = SightBetween(vector, end, out var hitPoint, clearance);
		if (!flag)
		{
			return new CombatSightSample(vector, vector, end, combatSight, combatSight, hitPoint, hitPoint);
		}
		Vector3 vector2 = SightEndpoint(player + new Vector3(0f, yOffset, 0f));
		CombatSight offset = SightBetween(vector2, end, out var hitPoint2, clearance);
		return new CombatSightSample(vector, vector2, end, combatSight, offset, hitPoint, hitPoint2, yOffset);
	}

	public unsafe static Vector3? BitmapGroundPoint(INavigationGrid map, Vector3 seed, float horizontalExtent = 0.4f, float verticalExtent = 1.6f)
	{
		Framework* ptr = Framework.Instance();
		BGCollisionModule* ptr2 = ((ptr == null) ? null : ptr->BGCollisionModule);
		if (ptr2 == null || ptr2->ShuttingDown || ptr2->SceneManager == null || ptr2->SceneManager->NumScenes == 0)
		{
			return null;
		}
		if (!BGCollisionModule.RaycastMaterialFilter(seed + new Vector3(0f, verticalExtent, 0f), new Vector3(0f, -1f, 0f), out var hitInfo, verticalExtent * 2f))
		{
			return null;
		}
		Vector3 point = hitInfo.Point;
		if (!CombatPositionPolicy.IsFinite(point))
		{
			return null;
		}
		float num = point.X - seed.X;
		float num2 = point.Z - seed.Z;
		if (num * num + num2 * num2 > horizontalExtent * horizontalExtent || Math.Abs(point.Y - seed.Y) > verticalExtent)
		{
			return null;
		}
		var (x, y) = map.WorldToGrid(point);
		if (!map.IsFree(x, y))
		{
			return null;
		}
		return point;
	}
}
