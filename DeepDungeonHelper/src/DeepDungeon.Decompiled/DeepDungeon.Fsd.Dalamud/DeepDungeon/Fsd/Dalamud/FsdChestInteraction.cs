// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud;

internal class FsdChestInteraction
{
	internal sealed class Env
	{
		internal Func<DateTime> Now = () => DateTime.UtcNow;

		internal Func<bool> InDeepDungeon = DeepDungeonHelper.IsInDeepDungeon;

		internal Func<bool> Casting = () => Service.Condition[ConditionFlag.Casting];

		internal Func<bool> Zoning = () => Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51];

		internal Func<(Vector3 pos, bool dead, float hpFrac, bool present)> PlayerState = () =>
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			return (localPlayer != null) ? (pos: localPlayer.Position, dead: localPlayer.IsDead, hpFrac: (float)localPlayer.CurrentHp / (float)Math.Max(1u, localPlayer.MaxHp), present: true) : (pos: default, dead: false, hpFrac: 0f, present: false);
		};

		internal Func<FloorChestEvidence, bool> LiveTargetMatches = (FloorChestEvidence e) => ResolveCurrentObject(e)?.IsTargetable ?? false;

		internal Action<string> Log = (string m) =>
		{
			Service.Log.Info(m);
		};

		internal Action<string> LogError = (string m) =>
		{
			Service.Log.Error(m);
		};

		internal Func<string> InteractionState = GameInteraction.DescribePlayerInteractionState;

		internal Func<FloorChestEvidence, bool?> LiveTargetable = (FloorChestEvidence e) => ResolveCurrentObject(e)?.IsTargetable;

		internal GameInteractionTrace LastInteractionTrace;

		internal Func<FloorChestEvidence, float, bool, (bool interacted, bool dispatched, string failure)> Interact;

		internal Env()
		{
			Interact = (FloorChestEvidence evidence, float maxDist, bool force) =>
			{
				IGameObject gameObject = ResolveCurrentObject(evidence);
				if (gameObject == null)
				{
					return (interacted: false, dispatched: false, failure: "live-target-unavailable");
				}
				bool item = GameInteraction.InteractWith(gameObject, maxDist, force, out string failure, out bool dispatched, out GameInteractionTrace trace);
				LastInteractionTrace = trace;
				return (interacted: item, dispatched: dispatched, failure: failure);
			};
		}
	}

	private readonly FsdSettings _configuration;

	private readonly IRunOptionsProvider _runOptionsProvider;

	internal bool InteractionAttemptedThisFrame { get; private set; }

	private const float NormalChestOpenTimeoutSeconds = 30f;

	private const float AggressiveChestOpenTimeoutSeconds = 10f;

	private const float BandedChestOpenTimeoutSeconds = 120f;

	private const float SilverHpThreshold = 0.85f;

	private const uint SilverCoffer = 2007357u;

	private const uint GoldCoffer = 2007358u;

	private const uint BandedCoffer = 2007543u;

	private static readonly HashSet<uint> BronzeChestIDs = new HashSet<uint>
	{
		782u, 783u, 784u, 785u, 786u, 787u, 788u, 789u, 790u, 802u,
		803u, 804u, 805u, 1036u, 1037u, 1038u, 1039u, 1040u, 1041u, 1042u,
		1043u, 1044u, 1045u, 1046u, 1047u, 1048u, 1049u, 1541u, 1542u, 1543u,
		1544u, 1545u, 1546u, 1547u, 1548u, 1549u, 1550u, 1551u, 1552u, 1553u,
		1554u, 1881u, 1882u, 1883u, 1884u, 1885u, 1886u, 1887u, 1888u, 1889u,
		1890u, 1891u, 1892u, 1893u, 1906u, 1907u, 1908u
	};

	private readonly Env _env;
    internal readonly GoldReceipt Gold = TwTrace.Enabled ? new() : null;

    // This permission is limited to live banded chests. It never enables hidden-point searches.
    internal Func<RunOptions, bool> CollectRevealed { get; init; } = static _ => false;

	public FsdChestInteraction(FsdSettings configuration, IRunOptionsProvider runOptionsProvider, Env? env = null)
	{
		_configuration = configuration;
		_runOptionsProvider = runOptionsProvider;
		_env = env ?? new Env();
	}

	internal void BeginFrameworkUpdate()
	{
		InteractionAttemptedThisFrame = false;
	}

	internal static bool HasInteraction(ChestInteractionAttempt? attempt)
	{
		if (attempt == null)
		{
			return true;
		}
		return attempt.EntityId != 0;
	}

	internal bool CanStart(ChestInteractionAttempt? attempt, ChestInteractionTarget waypoint)
	{
		if (attempt == null || attempt.Waypoint != waypoint)
		{
			return false;
		}
		if (waypoint.Kind != FloorChestKind.Silver)
		{
			return true;
		}
		(Vector3, bool, float, bool) tuple = _env.PlayerState();
		if (tuple.Item4)
		{
			return tuple.Item3 >= 0.85f;
		}
		return false;
	}

	internal bool IsTargetMissing(ChestInteractionAttempt? attempt, FloorObjectEvidenceSnapshot evidence)
	{
		FloorChestEvidence chest;
		if (attempt != null && evidence.Available)
		{
			return !TryFindWaypointChestEvidence(evidence, attempt.Waypoint, 0u, out chest);
		}
		return false;
	}

	internal bool IsAccepted(ChestInteractionAttempt? attempt, ChestInteractionTarget waypoint, FloorObjectEvidenceSnapshot? evidence, out ChestLifecycleSnapshot snapshot, out bool newlyAccepted)
	{
		if (attempt == null || attempt.Waypoint != waypoint)
		{
			snapshot = default;
			newlyAccepted = false;
			return false;
		}
		snapshot = Observe(attempt, evidence);
		newlyAccepted = snapshot.Decision.Complete && !attempt.AcceptanceRecorded;
		if (newlyAccepted)
		{
			attempt.AcceptanceRecorded = true;
            if (attempt.Gold?.IsOwner(attempt)==true)attempt.Gold.Report(attempt.Gold.Reopened?"reopen-confirmed":"accepted");
			snapshot = snapshot with
			{
				AcceptanceRecorded = true
			};
			FloorChestEvidence evidence2 = snapshot.Evidence;
			_env.Log($"[NecromancerChest] interaction-completed entity={attempt.EntityId}; calls={attempt.InteractionCallCount}; dispatches={attempt.NativeDispatchCount}; decision={snapshot.Decision.Status}; completionKind={evidence2.NativeCompletionKind}; evidenceSeqAtStart={snapshot.EvidenceSequenceAtStart}; evidenceSeq={snapshot.EvidenceSequence}; state={evidence2.State}; flags={evidence2.Flags}");
		}
		return snapshot.Decision.Complete;
	}

	internal ChestLifecycleSnapshot Observe(ChestInteractionAttempt? attempt, FloorObjectEvidenceSnapshot? evidence)
	{
		if (attempt == null)
		{
			return default;
		}
		FloorChestEvidence chest = default;
		long evidenceSequence = evidence?.RefreshSequence ?? 0;
		bool flag = (object)evidence != null && evidence.Available && TryFindWaypointChestEvidence(evidence, attempt.Waypoint, attempt.EntityId, out chest);
        if (flag && attempt.Gold?.IsOwner(attempt)==true && !attempt.Gold.SameObject(chest.Object.GameObjectId))
            return default;
		NativeTreasureCompletionDecision decision = NativeTreasureCompletionPlanner.Decide(new NativeTreasureCompletionSnapshot(attempt.EntityId != 0 && !attempt.NeedsCapacityRetry, attempt.EntityId, attempt.EvidenceSequenceAtStart, flag, flag ? chest.Object.EntityId : 0u, evidenceSequence, flag && chest.NativeStateAvailable, flag ? chest.NativeCompletionKind : NativeTreasureCompletionKind.Unavailable, flag && chest.Object.IsTargetable, (byte)(flag ? chest.State : Treasure.TreasureState.Unopened), (byte)(flag ? chest.Flags : Treasure.TreasureFlags.None), flag, (attempt.InteractionStartedAtUtc == DateTime.MinValue) ? 0.0 : (_env.Now() - attempt.InteractionStartedAtUtc).TotalSeconds, InteractionTiming.GetRetryInterval(_configuration.AggressiveChestInteraction).TotalSeconds));
		return new ChestLifecycleSnapshot(attempt.EntityId, attempt.InteractionStartedAtUtc, attempt.EvidenceSequenceAtStart, evidenceSequence, chest, decision, attempt.AcceptanceRecorded);
	}

	internal bool TryInteract(ChestInteractionAttempt? attempt, FloorObjectEvidenceSnapshot evidence, out ChestLifecycleSnapshot snapshot, out bool retry)
	{
		snapshot = default;
		retry = false;
		try
		{
			if (attempt == null)
			{
				return false;
			}
			InteractionAttemptedThisFrame = true;
			attempt.LastRejectionReason = null;
			if (attempt.Reapproaching)
			{
				return WaitForInteraction(attempt, "reapproaching", in snapshot);
			}
			bool aggressiveChestInteraction = _configuration.AggressiveChestInteraction;
			snapshot = Observe(attempt, evidence);
			if (snapshot.Decision.Complete)
			{
				return WaitForInteraction(attempt, "already-complete", in snapshot);
			}
			if (!aggressiveChestInteraction && attempt.EntityId != 0 && !attempt.AwaitingReopen && !snapshot.Decision.RetryInteraction)
			{
				return WaitForInteraction(attempt, "awaiting-completion-decision", in snapshot);
			}
			if (!_env.InDeepDungeon())
			{
				return RejectInteraction(attempt, "not-in-deep-dungeon");
			}
			long version;
			RunOptions current;
			do
			{
				version = _runOptionsProvider.Version;
				current = _runOptionsProvider.Current;
			}
			while (version != _runOptionsProvider.Version);
			if (!current.OpenGold && !current.OpenSilver && !current.OpenBronze && !IsAllowedChest(FloorChestKind.Banded, current))
			{
				return RejectInteraction(attempt, "no-enabled-targets");
			}
			if (!evidence.Available)
			{
				return RejectInteraction(attempt, "object-evidence-unavailable");
			}
			if (!CanAttemptInteraction(aggressiveChestInteraction))
			{
				return RejectInteraction(attempt, "casting-or-zoning");
			}
			(Vector3, bool, float, bool) tuple = _env.PlayerState();
			if (!tuple.Item4 || tuple.Item2)
			{
				return RejectInteraction(attempt, "player-unavailable-or-dead");
			}
			float interactionDistance = GetInteractionDistance();
			if (!TryFindWaypointChestEvidence(evidence, attempt.Waypoint, attempt.EntityId, out var chest))
			{
				return RejectInteraction(attempt, "waypoint-target-missing");
			}
			if (!chest.Object.IsTargetable)
			{
				return RejectInteraction(attempt, "waypoint-target-not-targetable");
			}
			if (!IsAllowedChest(chest.Kind, current))
			{
				return RejectInteraction(attempt, "waypoint-target-disabled");
			}
			if (!aggressiveChestInteraction && _env.Now() < attempt.NextInteractAt)
			{
				return WaitForInteraction(attempt, "retry-backoff", in snapshot);
			}
			if (!_env.LiveTargetMatches(chest) || !IsAllowedChest(chest.Kind, current))
			{
				return RejectInteraction(attempt, "live-target-unavailable-or-disabled");
			}
			float num = chest.Object.Position.X - tuple.Item1.X;
			float num2 = chest.Object.Position.Z - tuple.Item1.Z;
			if (!GetInteractionRange().Contains(tuple.Item1, chest.Object.Position))
			{
				return RejectInteraction(attempt, "horizontal-range-rejected", chest);
			}
			if (CombatPositionNavigation.Sight(tuple.Item1, chest.Object.Position, out var _) == CombatSight.Blocked)
			{
				return RejectInteraction(attempt, "line-of-sight-blocked", chest);
			}
			if (!CanStart(attempt, attempt.Waypoint))
			{
				return RejectInteraction(attempt, "silver-hp-or-waypoint-guard", chest);
			}
			bool flag = attempt.EntityId != 0;
			DateTime dateTime = _env.Now();
			attempt.NextInteractAt = dateTime.Add(InteractionTiming.GetRetryInterval(aggressiveChestInteraction));
			bool flag2 = chest.Kind == FloorChestKind.Banded;
			attempt.InteractionCallCount++;
			bool flag3 = dateTime >= attempt.NextNativeAttemptDiagnosticAt;
			if (flag3)
			{
				attempt.NextNativeAttemptDiagnosticAt = dateTime.AddSeconds(1.0);
				FloorChestEvidence evidence2 = snapshot.Evidence;
				_env.Log($"[NecromancerChest] interaction-call n={attempt.InteractionCallCount}; entity={chest.Object.EntityId}; gameObjectId={chest.Object.GameObjectId}; baseId={chest.Object.BaseId}; objectIndex={chest.Object.ObjectIndex}; kind={chest.Kind}; force={flag2}; distanceXZ={MathF.Sqrt(num * num + num2 * num2):F2}; deltaY={chest.Object.Position.Y - tuple.Item1.Y:F2}; maxDistance={interactionDistance:F2}; evidenceSequence={evidence.RefreshSequence}; decision={snapshot.Decision.Status}; complete={snapshot.Decision.Complete}; completionKind={evidence2.NativeCompletionKind}; evidenceState={evidence2.State}; evidenceFlags={evidence2.Flags}; before={DescribeInteractionState()}");
			}
			_env.LastInteractionTrace = default;
			var gold=chest.Kind==FloorChestKind.Gold ? Gold : null;
            if (gold!=null && !gold.Begin(attempt,chest.Object.EntityId,Environment.TickCount64,chest.Object.GameObjectId))
                return WaitForInteraction(attempt,"gold-receipt",in snapshot);
            bool silver=chest.Kind==FloorChestKind.Silver;
            if (silver) attempt.BeginSilver(chest.Object.EntityId);
            (bool,bool,string) tuple2=default;
            try
            {
                tuple2=_env.Interact(chest,interactionDistance,flag2);
                if (gold!=null && tuple2.Item2)
                {
                    // Publish the successful dispatch before accepting asynchronous replies.
                    attempt.EntityId=chest.Object.EntityId;
                    attempt.NativeDispatchCount++;
                    attempt.InteractionStartedAtUtc=dateTime;
                    attempt.EvidenceSequenceAtStart=evidence.RefreshSequence;
                    attempt.AcceptanceRecorded=false;
                }
            }
            finally
            {
                gold?.End(attempt,tuple2.Item2);
                if (silver) attempt.EndSilver(tuple2.Item2);
            }
			bool item = tuple2.Item1;
			bool item2 = tuple2.Item2;
			string item3 = tuple2.Item3;
			GameInteractionTrace lastInteractionTrace = _env.LastInteractionTrace;
			if (item2)
			{
				if (gold==null) attempt.NativeDispatchCount++;
				attempt.LastNativeReturn = lastInteractionTrace.RawReturn;
			}
			if (flag3)
			{
				_env.Log($"[NecromancerChest] native-result n={attempt.InteractionCallCount}; dispatches={attempt.NativeDispatchCount}; callEntered={lastInteractionTrace.NativeCallEntered}; dispatched={item2}; nativeKind={lastInteractionTrace.NativeKind?.ToString() ?? "unknown"}; rangeAllowed={lastInteractionTrace.RangeAllowed?.ToString() ?? "not-checked"}; checkLineOfSightRequested=true; rawReturn={(lastInteractionTrace.RawReturn.HasValue ? ("0x" + lastInteractionTrace.RawReturn.Value.ToString("X")) : "unknown")}; nonzero={item}; reason={item3}; evidenceTargetable={snapshot.Evidence.Object.IsTargetable}; liveTargetableAfter={DescribeLiveTargetable(chest)}; after={DescribeInteractionState()}");
			}
			if (!item2)
			{
				return RejectInteraction(attempt, item3, chest);
			}
			if (attempt.AwaitingSilverReopen)
			{
				attempt.AwaitingSilverReopen = false;
				attempt.SilverReopenDispatched = true;
			}
			attempt.EntityId = chest.Object.EntityId;
			attempt.InteractionStartedAtUtc = dateTime;
			attempt.EvidenceSequenceAtStart = evidence.RefreshSequence;
			attempt.AcceptanceRecorded = false;
			retry = flag;
			snapshot = Observe(attempt, evidence);
			return true;
		}
		catch (Exception value)
		{
			_env.LogError($"[NecromancerChest] Interaction error: {value}");
			return false;
		}
	}

	private bool RejectInteraction(ChestInteractionAttempt attempt, string reason, FloorChestEvidence? chest = null)
	{
		attempt.LastRejectionReason = reason;
		DateTime dateTime = _env.Now();
		if (dateTime < attempt.NextRejectionDiagnosticAt)
		{
			return false;
		}
		attempt.NextRejectionDiagnosticAt = dateTime.AddSeconds(3.0);
		(Vector3, bool, float, bool) tuple = _env.PlayerState();
		Vector3 vector = chest?.Object.Position ?? attempt.Waypoint.Position;
		Vector3 vector2 = ((!tuple.Item4) ? Vector3.Zero : (vector - tuple.Item1));
		RunOptions current = _runOptionsProvider.Current;
		_env.Log($"[NecromancerChest] interaction-rejected reason={reason}; type={attempt.Waypoint.Kind}; attemptEntity={attempt.EntityId}; targetEntity={chest?.Object.EntityId}; targetKind={chest?.Kind}; targetGameObjectId={chest?.Object.GameObjectId}; distanceXZ={MathF.Sqrt(vector2.X * vector2.X + vector2.Z * vector2.Z):F2}; deltaY={vector2.Y:F2}; maxDistance={GetInteractionDistance():F2}; calls={attempt.InteractionCallCount}; dispatches={attempt.NativeDispatchCount}; casting={_env.Casting()}; zoning={_env.Zoning()}; state={DescribeInteractionState()}; aggressive={_configuration.AggressiveChestInteraction}; gold={current.OpenGold}; silver={current.OpenSilver}; bronze={current.OpenBronze}");
		return false;
	}

	private string DescribeInteractionState()
	{
		try
		{
			return _env.InteractionState();
		}
		catch (Exception ex)
		{
			return "unavailable:" + ex.GetType().Name;
		}
	}

	private string DescribeLiveTargetable(FloorChestEvidence evidence)
	{
		try
		{
			return _env.LiveTargetable(evidence)?.ToString() ?? "unknown";
		}
		catch (Exception ex)
		{
			return "unavailable:" + ex.GetType().Name;
		}
	}

	private bool WaitForInteraction(ChestInteractionAttempt attempt, string reason, in ChestLifecycleSnapshot snapshot)
	{
		DateTime dateTime = _env.Now();
		if (attempt.LastWaitDiagnosticReason == reason && dateTime < attempt.NextWaitDiagnosticAt)
		{
			return false;
		}
		attempt.LastWaitDiagnosticReason = reason;
		attempt.NextWaitDiagnosticAt = dateTime.AddSeconds(3.0);
		bool flag = !snapshot.Equals(default);
		FloorChestEvidence evidence = snapshot.Evidence;
		string text = ((attempt.InteractionStartedAtUtc == DateTime.MinValue) ? "none" : (dateTime - attempt.InteractionStartedAtUtc).TotalSeconds.ToString("0.0"));
		Vector3 position = attempt.Waypoint.Position;
		_env.Log($"[NecromancerChest] interaction-wait reason={reason}; waypoint={attempt.Waypoint.Kind}@({position.X:F1},{position.Y:F1},{position.Z:F1}); entity={attempt.EntityId}; calls={attempt.InteractionCallCount}; dispatches={attempt.NativeDispatchCount}; " + (flag ? $"decision={snapshot.Decision.Status}; complete={snapshot.Decision.Complete}; evidenceSeqAtStart={snapshot.EvidenceSequenceAtStart}; evidenceSeq={snapshot.EvidenceSequence}; completionKind={evidence.NativeCompletionKind}; targetable={evidence.Object.IsTargetable}; state={evidence.State}; flags={evidence.Flags}; " : "snapshot=none; ") + "elapsedSinceInteraction=" + text + "s; " + $"nextRetryIn={(attempt.NextInteractAt - dateTime).TotalSeconds:0.0}s");
		return false;
	}

	private static bool TryFindWaypointChestEvidence(FloorObjectEvidenceSnapshot evidence, ChestInteractionTarget waypoint, uint expectedEntityId, out FloorChestEvidence chest)
	{
		for (int i = 0; i < evidence.Chests.Count; i++)
		{
			chest = evidence.Chests[i];
			if (!(Vector3.Distance(chest.Object.Position, waypoint.Position) >= 0.5f) && chest.Kind == waypoint.Kind && (expectedEntityId == 0 || chest.Object.EntityId == expectedEntityId))
			{
				return true;
			}
		}
		chest = default;
		return false;
	}

	internal bool TryBeginOrContinueReapproach(ChestInteractionAttempt? attempt, Vector3 playerPosition, out bool started)
	{
		started = false;
		if (attempt == null)
		{
			return false;
		}
		if (attempt.Reapproaching)
		{
			return true;
		}
		if (GetInteractionRange().Contains(playerPosition, attempt.Waypoint.Position))
		{
			return false;
		}
		attempt.Reapproaching = true;
		started = true;
		return true;
	}

	internal void FinishReapproach(ChestInteractionAttempt attempt)
	{
		attempt.Reapproaching = false;
		attempt.NextInteractAt = DateTime.MinValue;
	}

	internal float GetOpenTimeoutSeconds(ChestInteractionTarget waypoint)
	{
		if (waypoint.Kind == FloorChestKind.Banded)
		{
			return 120f;
		}
		if (!_configuration.AggressiveChestInteraction)
		{
			return 30f;
		}
		return 10f;
	}

	internal NavigationRange GetInteractionRange()
	{
		return new NavigationRange(GetInteractionDistance());
	}

	internal float GetInteractionDistance()
	{
		return Math.Clamp(_configuration.NecromancerChestInteractDistance, 0.5f, 2f);
	}

	internal ChestPositionObservation ObserveChestPosition(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
	{
		(Vector3, bool, float, bool) tuple = _env.PlayerState();
		FloorChestEvidence chest = default;
		bool flag = (object)evidence != null && evidence.Available && TryFindWaypointChestEvidence(evidence, attempt.Waypoint, attempt.EntityId, out chest);
		Vector3 position = (flag ? chest.Object.Position : attempt.Waypoint.Position);
		NavigationRange interactionRange = GetInteractionRange();
		bool inRange = flag && tuple.Item4 && interactionRange.Contains(tuple.Item1, chest.Object.Position);
		bool sightBlocked = false;
		CombatSight normalSight = CombatSight.Unknown;
		CombatSight offsetSight = CombatSight.Unknown;
		bool hasYOffset = false;
		if (flag && tuple.Item4)
		{
			CombatSightSample sightSample = CombatPositionNavigation.SampleSight(tuple.Item1, chest.Object.Position, 0f, CombatPositionNavigation.CurrentYOffset);
			sightBlocked = sightSample.Blocked;
			normalSight = sightSample.Normal;
			offsetSight = sightSample.Offset;
			hasYOffset = sightSample.HasOffset;
		}
		NativeTreasureCompletionDecision decision = Observe(attempt, evidence).Decision;
		bool waitingForReply = attempt.EntityId != 0 && !attempt.NeedsCapacityRetry && !decision.Complete && !decision.RetryInteraction;
		return new ChestPositionObservation(flag, waitingForReply, inRange, sightBlocked, flag ? chest.Object.GameObjectId : 0, position, interactionRange, normalSight, offsetSight, hasYOffset);
	}

	private static IGameObject? ResolveCurrentObject(FloorChestEvidence evidence)
	{
		IGameObject gameObject = Service.GameObjects[evidence.Object.ObjectIndex];
		if (gameObject == null || gameObject.GameObjectId != evidence.Object.GameObjectId || gameObject.EntityId != evidence.Object.EntityId || gameObject.BaseId != evidence.Object.BaseId || !TryClassify(gameObject, out var kind) || kind != evidence.Kind)
		{
			return null;
		}
		return gameObject;
	}

	internal static bool IsGold(IGameObject obj)
	{
		return obj.BaseId == 2007358;
	}

	internal static bool IsSilver(IGameObject obj)
	{
		return obj.BaseId == 2007357;
	}

	internal static bool IsBanded(IGameObject obj)
	{
		return obj.BaseId == 2007543;
	}

	internal static bool IsBronze(IGameObject obj)
	{
		return BronzeChestIDs.Contains(obj.BaseId);
	}

	internal static bool TryClassify(IGameObject obj, out FloorChestKind kind)
	{
		if (IsBanded(obj))
		{
			kind = FloorChestKind.Banded;
			return true;
		}
		if (IsGold(obj))
		{
			kind = FloorChestKind.Gold;
			return true;
		}
		if (IsSilver(obj))
		{
			kind = FloorChestKind.Silver;
			return true;
		}
		if (IsBronze(obj))
		{
			kind = FloorChestKind.Bronze;
			return true;
		}
		kind = FloorChestKind.Bronze;
		return false;
	}

	private bool IsAllowedChest(IGameObject obj, RunOptions opts)
	{
		if (IsBanded(obj))
		{
			return IsAllowedChest(FloorChestKind.Banded, opts);
		}
		if (opts.OpenGold && IsGold(obj))
		{
			return true;
		}
		if (opts.OpenSilver && IsSilver(obj))
		{
			return true;
		}
		if (opts.OpenBronze && IsBronze(obj))
		{
			return true;
		}
		return false;
	}

	internal bool IsAllowedChest(FloorChestKind kind, RunOptions opts)
	{
		return kind switch
		{
			FloorChestKind.Banded => opts.BandedEnabled || CollectRevealed(opts),
			FloorChestKind.Gold => opts.OpenGold, 
			FloorChestKind.Silver => opts.OpenSilver, 
			FloorChestKind.Bronze => opts.OpenBronze, 
			_ => false, 
		};
	}

	private bool CanAttemptInteraction(bool aggressiveInteraction)
	{
		if (aggressiveInteraction || !_env.Casting())
		{
			return !_env.Zoning();
		}
		return false;
	}
}
