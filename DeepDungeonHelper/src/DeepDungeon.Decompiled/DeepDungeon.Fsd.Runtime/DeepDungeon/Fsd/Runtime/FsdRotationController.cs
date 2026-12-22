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

	public FsdRotationProvider? FailedProvider { get; private set; }

	public bool DesiredEnabled { get; private set; }

	public void Update(bool runActive, FarmingMode? mode, in DeepDungeonStateSnapshot state, bool inCombat, FsdRotationSettings settings, bool suppressOutput = false, long preparationSequence = 0L, bool playerAvailable = true)
	{
		if (!runActive || !settings.TryValidate(out string _))
		{
			Reset();
			return;
		}
		if (!state.IsInDeepDungeonTerritory || !state.IsInDuty)
		{
			_inDuty = (_inCombat = false);
			_preparationSequence = 0L;
			return;
		}
		if (!state.IsValid || state.IsTransitioning || !playerAvailable)
		{
			return;
		}
		bool flag = !suppressOutput && state.FloorKind != DeepDungeonFloorKind.Result;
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
		bool flag3 = flag;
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
		_inDuty = true;
		DesiredEnabled = flag3;
		_provider = settings.Provider;
		_customCommand = text;
		_inCombat = inCombat;
		_preparationSequence = preparationSequence;
		if (text2 != null)
		{
			FsdRotationState before = readState(_provider);
			bool flag4 = setEnabled(_provider, flag3, text);
			FsdRotationState after = readState(_provider);
			FailedProvider = (flag4 ? ((FsdRotationProvider?)null) : new FsdRotationProvider?(_provider));
			record?.Invoke(new FsdRotationControlEvent(_provider, flag3, before, after, flag4, text2, state.DungeonId, state.Floor));
		}
	}

	public void Reset()
	{
		bool inCombat = (DesiredEnabled = false);
		_inDuty = (_inCombat = inCombat);
		_preparationSequence = 0L;
		FailedProvider = null;
	}
}
