#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud.Coord;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Movement;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Utilities;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal sealed class MechanicExecutionController(EncounterMechanicHost host) : IDisposable
{
	private readonly DirectMovementController _movement = new DirectMovementController("mechanic restriction");

	private readonly MechanicActionGate _actions = new MechanicActionGate(host);

	private DateTime _nextCancel;

	private ulong _restoreAutosTarget;
    private ulong _restorePlayer;
    private uint _restoreArea;
    private bool _restoreGaze;
    private bool _requireEngaged;

    internal readonly record struct FacingSample(float FirstBefore, float FrameBefore,
        float? LastRequested, float? FollowingFrame, int FaceCalls, int RotationCalls, bool MovementInputSeen)
    {
        internal long Window { get; init; }
        public float After { get; init; }
        public float ActualMargin { get; init; }
        public float? FollowingMargin { get; init; }
        public bool Rebounded { get; init; }
        public bool Manual { get; init; }
        public int Rebounds { get; init; }
        public int CheckedFrames { get; init; }
        public int UnsafeFrames { get; init; }
        public bool MotionLayout { get; init; }
        public float? Interpolation { get; init; }
        public int MotionCorrections { get; init; }
        public float? AfterControls { get; init; }
        public float? ControlMargin { get; init; }
        public int LateOverrides { get; init; }
        public int LateCorrections { get; init; }
    }
    internal FacingSample? Facing { get; private set; }
    private readonly GazeFacingPolicy _feedback = new();
    private Vector3? _lastPosition;
    private DateTime _nextLateCorrection;
    internal static bool RefreshFearFacing(uint? action,float? remaining,bool refreshed,bool manual) =>
        action==32896 && !refreshed && !manual && remaining is >0 and <=0.85f;

    internal static bool NeedsFacing(float observed, float desired) =>
        float.IsFinite(observed) && float.IsFinite(desired) &&
        MathF.Abs(MathF.IEEERemainder(observed-desired,MathF.Tau)) > 0.04f;

    internal static Vector3 FacingPoint(Vector3 player, float heading) =>
        player + new Vector3(MathF.Sin(heading),0,MathF.Cos(heading))*5f;

	internal bool CapturesActionCalls => _actions.CapturesActionCalls;

	public unsafe void Update(ExecutionRestrictions restrictions, DateTime now, float? gazeHeading = null)
	{
		ExecutionRestrictions restrictions2 = MechanicExecutionState.Restrictions;
        bool wasGazing = _actions.GazeActive;
        _actions.GazeActive = gazeHeading.HasValue;
		MechanicExecutionState.Publish(restrictions);
		_actions.ActionsBlocked = MechanicExecutionState.ActionsBlocked;
		if (restrictions2 != restrictions)
		{
			Service.Log.Info($"[Encounter] execution restrictions: {restrictions2} -> {restrictions}");
		}
		bool flag = (restrictions & ExecutionRestrictions.Movement) != 0;
		if (_movement.SuppressInput != flag)
		{
			_movement.SuppressInput = flag;
		}
		ActionManager* ptr = ActionManager.Instance();
		UIState* ptr2 = UIState.Instance();
		if ((restrictions & ExecutionRestrictions.Actions) != 0 || gazeHeading.HasValue)
		{
			if (ptr != null && ptr->ActionQueued &&
                MechanicActionGate.Blocked(_actions.ActionsBlocked, gazeHeading.HasValue, ptr->QueuedActionType, ptr->QueuedActionId))
			{
				ptr->ActionQueued = false;
			}
			if (_restoreAutosTarget != 0 && gazeHeading.HasValue) _restoreGaze = true;
            if (ptr2 != null && ptr2->WeaponState.AutoAttackState.Get())
			{
				if (!wasGazing && (restrictions2 & ExecutionRestrictions.Actions) == 0)
				{
					_restoreAutosTarget = Service.TargetManager.Target?.GameObjectId ?? 0;
                    _restorePlayer = Service.LocalPlayer?.GameObjectId ?? 0;
                    _restoreArea = Service.ClientState.TerritoryType;
                    _restoreGaze = gazeHeading.HasValue;
                    _requireEngaged = Service.Condition[global::Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat];
				}
				_actions.ActionsBlocked = false;
				try
				{
					ptr2->WeaponState.AutoAttackState.Set(newState: false);
				}
				finally
				{
					_actions.ActionsBlocked = MechanicExecutionState.ActionsBlocked;
				}
			}
		}
		else if (_restoreAutosTarget != 0L)
		{
			if (ptr2 != null)
			{
				IPlayerCharacter? localPlayer = Service.LocalPlayer;
				if (localPlayer != null && !localPlayer.IsDead &&
                    Service.TargetManager.Target is { IsTargetable:true } target && !target.IsDead &&
                    target.GameObjectId == _restoreAutosTarget && localPlayer.GameObjectId == _restorePlayer &&
                    Service.ClientState.TerritoryType == _restoreArea &&
                    (!_restoreGaze || _requireEngaged && !GameState.DutyState.IsClientTransitioning &&
                        Service.Condition[global::Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]))
				{
					ptr2->WeaponState.AutoAttackState.Set(newState: true);
				}
			}
			_restoreAutosTarget = 0uL;
		}
		if ((restrictions & ExecutionRestrictions.CancelCast) != 0 || gazeHeading.HasValue)
		{
			if (ptr2 != null)
			{
				IPlayerCharacter? localPlayer2 = Service.LocalPlayer;
				if (localPlayer2 != null && localPlayer2.IsCasting && now >= _nextCancel &&
                    ((restrictions & ExecutionRestrictions.CancelCast) != 0 || (ActionType)localPlayer2.CastActionType == ActionType.Action))
				{
					ptr2->Hotbar.CancelCast();
					_nextCancel = now.AddMilliseconds(250.0);
				}
			}
		}
		else
		{
			_nextCancel = default;
		}
        if (gazeHeading.HasValue) UpdateFacing(ptr, now, wasGazing);
        else if (wasGazing)
        {
            _feedback.Clear();
            _lastPosition = null;
        }
    }

    internal static bool NeedsLateCorrection(float initialMargin, float lateMargin, bool manual,
        bool stationary, bool locked, bool conflict) => initialMargin > 0 && lateMargin <= 0 &&
        !manual && stationary && !locked && !conflict;

    // DDH updates the orbit controller, floor operation and rotation provider
    // between these two samples. Distinguish a same-frame overwrite here from
    // a later game/client update. Never rewrite a moving player's direction here.
    internal unsafe void AfterControls(DateTime now)
    {
        if (!_actions.GazeActive || host.GazeTurn is not { } turn || Facing is not { } sample ||
            sample.Window != host.Gaze.PrimaryWindow || Service.LocalPlayer is not { IsDead:false } player ||
            player.Address == 0 || !float.IsFinite(player.Rotation) || GameState.DutyState.IsClientTransitioning)
            return;
        float late = player.Rotation;
        float margin = host.Gaze.Margin(late);
        bool manual = sample.Manual || UserMovementInput.IsActive;
        bool changed = host.Gaze.Margin(sample.After) > 0 && margin <= 0 && !manual;
        bool stationary = _lastPosition is { } previous && Vector3.DistanceSquared(previous, player.Position) < .00001f &&
            DirectMovementController.ActiveOwner == null;
        bool correct = now >= _nextLateCorrection && NeedsLateCorrection(host.Gaze.Margin(sample.After),margin,
            manual,stationary,MechanicExecutionState.MovementBlocked,host.Gaze.Conflict);
        if (correct)
        {
            ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)player.Address)->SetRotation(turn.Heading);
            _nextLateCorrection = now.AddMilliseconds(45);
        }
        var result = sample with
        {
            AfterControls = late, ControlMargin = margin, MovementInputSeen = sample.MovementInputSeen || manual,
            LateOverrides = sample.LateOverrides + (changed ? 1 : 0),
            LateCorrections = sample.LateCorrections + (correct ? 1 : 0)
        };
        Facing = result;
        host.Gaze.SaveLateSample(result);
    }

    internal static bool CanCounterRebound(bool repeated, bool stationary, bool manual,
        float before, float? interpolation, float nowMargin, bool conflict) =>
        repeated && stationary && !manual && !conflict && nowMargin <= 0 &&
        interpolation is float target && float.IsFinite(target) && MathF.Abs(target) > .0001f &&
        DeepDungeonGaze.Difference(target, before) < .0001f;

    private unsafe void UpdateFacing(ActionManager* manager, DateTime now, bool wasGazing)
    {
        if (host.GazeTurn is not { } turn || Service.LocalPlayer is not { IsDead:false } player ||
            player.Address == 0 || !float.IsFinite(player.Rotation))
        {
            _feedback.Clear();
            _lastPosition = null;
            return;
        }
        var gaze = host.Gaze;
        float before = player.Rotation;
        float margin = gaze.Margin(before);
        bool manual = UserMovementInput.IsActive;
        bool stationary = _lastPosition.HasValue && Vector3.DistanceSquared(_lastPosition.Value, player.Position) < .00001f;
        _lastPosition = player.Position;
        var plan = _feedback.Observe(gaze.PrimaryWindow, turn, now, before, margin, manual, gaze.HasUnsettledFear);
        var sample = wasGazing && Facing is { } old && old.Window == gaze.PrimaryWindow ? old :
            new FacingSample(before, before, null, null, 0, 0, false) { Window = gaze.PrimaryWindow };
        var interpolation = plan.CounterRebound && stationary ? GazeMotionCompat.Read(player.Address) : null;
        bool native = false;
        if (plan.Correct)
        {
            if (plan.Native && manager != null)
            {
                var aim = FacingPoint(player.Position, turn.Heading);
                manager->AutoFaceTargetPosition(&aim, 0xE0000000uL);
                native = true;
                sample = sample with { FaceCalls = sample.FaceCalls + 1 };
            }
            // Some clients disable automatic facing. A repeated unsafe readback
            // matching the stale interpolation target is stronger evidence than
            // a successful write. Never change the movement owner or steer.
            if (CanCounterRebound(plan.CounterRebound, stationary, manual, before, interpolation, margin, gaze.Conflict)
                && GazeMotionCompat.Correct(player.Address, interpolation!.Value, turn.Heading))
                sample = sample with { MotionCorrections = sample.MotionCorrections + 1 };
            if (NeedsFacing(player.Rotation, turn.Heading))
            {
                var character = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)player.Address;
                character->SetRotation(turn.Heading);
                sample = sample with { RotationCalls = sample.RotationCalls + 1 };
            }
            _feedback.Sent(now, plan, native, turn.Heading, gaze.Margin(player.Rotation));
            sample = sample with { LastRequested = turn.Heading };
        }
        Facing = sample with
        {
            FrameBefore = before, After = player.Rotation, ActualMargin = margin,
            FollowingFrame = _feedback.FollowingFrame, FollowingMargin = _feedback.FollowingMargin,
            MovementInputSeen = sample.MovementInputSeen || manual, Manual = manual,
            Rebounds = _feedback.Rebounds, UnsafeFrames = _feedback.UnsafeFrames,
            CheckedFrames = _feedback.CheckedFrames, Rebounded = _feedback.Rebounded,
            Interpolation = interpolation, MotionLayout = GazeMotionCompat.Available
        };
    }

	public void Dispose()
	{
		MechanicExecutionState.Publish(ExecutionRestrictions.None);
		_actions.ActionsBlocked = false;
		_actions.Dispose();
		_movement.Dispose();
	}
}
