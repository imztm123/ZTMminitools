using System;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public sealed class FsdRotationController(Func<FsdRotationProvider, FsdRotationState> readState, Func<FsdRotationProvider, bool, string, bool> setEnabled, Action<FsdRotationControlEvent>? record = null)
{
	private bool _inDuty;

	private bool _inCombat;

	private FsdRotationProvider _provider;

	private string _customCommand = string.Empty;

	private long _preparationSequence;

    // If the provider was already off, a look-away must not switch it on.
    private (FsdRotationProvider Provider, uint Dungeon, byte Floor)? _leaveOff;

	public FsdRotationProvider? FailedProvider { get; private set; }

	public bool DesiredEnabled { get; private set; }

	public void Update(bool runActive, FarmingMode? mode, in DeepDungeonStateSnapshot state, bool inCombat, FsdRotationSettings settings, bool suppressOutput = false, long preparationSequence = 0L, bool playerAvailable = true)
        => UpdateWithGaze(runActive, mode, in state, inCombat, settings, suppressOutput, preparationSequence, playerAvailable);

    public void UpdateWithGaze(bool runActive, FarmingMode? mode, in DeepDungeonStateSnapshot state, bool inCombat, FsdRotationSettings settings, bool suppressOutput = false, long preparationSequence = 0L, bool playerAvailable = true, bool gazePause = false, bool revivalPause = false)
	{
		if (!runActive || !settings.TryValidate(out string _))
		{
			Reset();
			return;
		}
		if (!state.IsInDeepDungeonTerritory || !state.IsInDuty)
		{
			_inDuty = (_inCombat = false);
            _leaveOff = null;
			_preparationSequence = 0L;
			return;
		}
		bool pauseOnDeath=revivalPause && _inDuty && DesiredEnabled && _provider==settings.Provider;
        if (!state.IsValid || state.IsTransitioning || (!playerAvailable && !pauseOnDeath))
		{
			return;
		}
		bool flag = !revivalPause && !suppressOutput && state.FloorKind != DeepDungeonFloorKind.Result;
		bool flag2;
		if (flag)
		{
			if (mode.HasValue)
			{
				FarmingMode valueOrDefault = mode.GetValueOrDefault();
				if ((uint)(valueOrDefault - 1) <= 1u)
				{
					flag2 = true;
					goto IL_008f;
				}
			}
			flag2 = false;
			goto IL_008f;
		}
		goto IL_0096;
		IL_008f:
		flag = !flag2;
		goto IL_0096;
		IL_0096:
		bool temporaryGaze = flag && gazePause;
        bool flag3 = flag && !gazePause;
		string text = (flag3 ? settings.CustomEnableCommand : settings.CustomDisableCommand) ?? string.Empty;
		string text2;
		if (_inDuty)
		{
			if (DesiredEnabled != flag3)
			{
				text2 = "output-policy-changed";
			}
			else if (_provider != settings.Provider || _customCommand != text)
			{
				text2 = "configuration-changed";
			}
			else if (flag3 && preparationSequence > 0 && preparationSequence != _preparationSequence)
			{
				text2 = "combat-preparation";
			}
			else
			{
				text2 = (((flag3 & inCombat) && !_inCombat) ? "combat-started" : null);
			}
		}
		else
		{
			text2 = "duty-entry";
		}
        bool ownedOutput = _inDuty && DesiredEnabled && _provider == settings.Provider && FailedProvider == null;
        var scope = (settings.Provider, state.DungeonId, state.Floor);
        if (_leaveOff != scope) _leaveOff = null;
		_inDuty = true;
		DesiredEnabled = flag3;
		_provider = settings.Provider;
		_customCommand = text;
		_inCombat = inCombat;
		_preparationSequence = preparationSequence;
		if (text2 != null)
		{
			if (flag3 && _leaveOff.HasValue)
            {
                // Consume just this automatic resume. Normal future start and
                // preparation events still belong to the ordinary policy.
                _leaveOff = null;
                return;
            }
            FsdRotationState before = readState(_provider);
            if (temporaryGaze &&
                (before == FsdRotationState.Off || !ownedOutput && before == FsdRotationState.Unknown))
            {
                _leaveOff = scope;
                return;
            }
			bool flag4 = setEnabled(_provider, flag3, text);
			FsdRotationState after = readState(_provider);
			if ((temporaryGaze || pauseOnDeath) && !flag4)
            {
                // The action gate still blocks turning attacks. A provider
                // declining a temporary pause cannot cancel an escape path.
                // Never suppress a genuine duty-entry or enable failure.
                text2 = pauseOnDeath ? "revival-pause-declined" : "gaze-pause-declined";
                if (temporaryGaze && after != FsdRotationState.Off) _leaveOff = scope;
            }
            else FailedProvider = flag4 ? null : _provider;
			record?.Invoke(new FsdRotationControlEvent(_provider, flag3, before, after, flag4, text2, state.DungeonId, state.Floor));
		}
	}

    // Recovery is best effort. Repeating a custom slash command could toggle
    // the user's rotation off; only use providers with explicit start semantics.
    internal bool RecoverStalled(in DeepDungeonStateSnapshot state, FsdRotationProvider provider,
        bool restart, bool blocked)
    {
        if (blocked || !_inDuty || !_inCombat || !DesiredEnabled || _leaveOff.HasValue ||
            FailedProvider.HasValue || provider != _provider || provider == FsdRotationProvider.Custom ||
            !state.IsValid || !state.IsInDuty || !state.IsInDeepDungeonTerritory || state.IsTransitioning ||
            state.FloorKind != DeepDungeonFloorKind.Mob) return false;
        var before = readState(provider);
        if (before == FsdRotationState.Unavailable) return false;
        bool stopped = false;
        if (restart && before != FsdRotationState.Off &&
            provider is FsdRotationProvider.AEAssist4 or FsdRotationProvider.PromeRotation)
            stopped = setEnabled(provider,false,string.Empty);
        // No deferred enable can fire after zoning or after the run has stopped.
        bool accepted = setEnabled(provider,true,string.Empty);
        var after = readState(provider);
        if (stopped && !accepted && after != FsdRotationState.On) FailedProvider = provider;
        record?.Invoke(new FsdRotationControlEvent(provider,true,before,after,accepted,
            stopped ? "combat-stall-restart" : "combat-stall-reassert",state.DungeonId,state.Floor));
        return accepted;
    }

	public void Reset()
	{
		bool inCombat = (DesiredEnabled = false);
		_inDuty = (_inCombat = inCombat);
		_preparationSequence = 0L;
		FailedProvider = null;
        _leaveOff = null;
	}
}
