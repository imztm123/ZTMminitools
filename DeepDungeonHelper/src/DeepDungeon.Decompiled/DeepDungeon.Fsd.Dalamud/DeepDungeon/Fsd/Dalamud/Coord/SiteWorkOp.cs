using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Search;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class SiteWorkOp : FloorOperation
{
	private const int OpPriority = 10;

	private const int MaxNavAttempts = 6;

	private static readonly NavigationRange CandidateRange = new NavigationRange(1.4f);

	private const float CandidateDwellSeconds = 3f;

	private static readonly NavigationRange RoomProbeRange = new NavigationRange(2.5f);

	private const float IntelSettleSeconds = 1f;

	private const float RevealMatchRadius = 4f;

	private readonly ObjectiveSite _site;

	private readonly SiteWorkToken _token;

	private readonly Func<bool> _hoardAcquired;

	private readonly PassageMovementGuard _passageMovement;
	internal string PassageProblem { get; private set; }

	private NavigateOp _nav;

	private int _noStandAttempts;

	private float _dwellSec;

	private bool _dwelled;

	private long _evidenceAtDwell = -1L;

	private DateTime _lastTickUtc = DateTime.MinValue;

	private long _lastRevealEvidenceSequence = long.MinValue;

	internal SiteWorkToken Token => _token;

	internal string WorkKey => _token.Key;

	internal ObjectiveSiteKind SiteKind => _site.Kind;

	internal override bool ProtectsCommit => _dwellSec > 0f;

	internal SiteWorkOp(in ObjectiveSite site, SiteWorkToken token, Func<bool> hoardAcquired)
		: base(ObjectiveFor(site.Kind), 10, 6)
	{
		_site = site;
		_token = token;
		_hoardAcquired = hoardAcquired;
		ObjectiveSiteKind kind = site.Kind;
		if (kind == ObjectiveSiteKind.PassageSearch) _passageMovement = new PassageMovementGuard();
		_nav = new NavigateOp(site.Position, 10, 6, (kind == ObjectiveSiteKind.RoomProbe || kind == ObjectiveSiteKind.PassageSearch) ? RoomProbeRange.Radius : CandidateRange.Radius);
	}

	private static FloorObjectiveKind ObjectiveFor(ObjectiveSiteKind kind)
	{
		switch (kind)
		{
		case ObjectiveSiteKind.HoardIndicator:
		case ObjectiveSiteKind.Hoard:
			return FloorObjectiveKind.CompleteKnownHoard;
		case ObjectiveSiteKind.PassageSearch:
			return FloorObjectiveKind.FindPassage;
		default:
			return FloorObjectiveKind.DiscoverHoard;
		}
	}

	internal override string Describe()
	{
		return $"{_site.Kind} {_token.Key} dwell={_dwellSec:0.0} nav={_nav.Attempts}/{_nav.MaxAttempts}";
	}

	internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		float num = ((_lastTickUtc == DateTime.MinValue) ? 0f : Math.Clamp((float)(now - _lastTickUtc).TotalSeconds, 0f, 0.5f));
		_lastTickUtc = now;
		ObjectiveSiteKind kind = _site.Kind;
		bool flag = kind == ObjectiveSiteKind.RoomProbe || kind == ObjectiveSiteKind.PassageSearch;
		NavigationRange navigationRange = (flag ? RoomProbeRange : CandidateRange);
		float num2 = (flag ? 1f : 3f);
		bool flag2 = navigationRange.HasArrived(facts.PlayerPosition, _site.Position);
		kind = _site.Kind;
		bool flag3 = kind == ObjectiveSiteKind.HoardIndicator || kind == ObjectiveSiteKind.Hoard;
		if (flag3)
		{
			if (_hoardAcquired())
			{
				return OpStatus.Succeeded;
			}
			FloorObjectEvidenceSnapshot evidence = facts.Evidence;
			if ((object)evidence != null && evidence.Available && evidence.RefreshSequence != _lastRevealEvidenceSequence)
			{
				_lastRevealEvidenceSequence = evidence.RefreshSequence;
				if (BandedChestLocator.TryFindNearestAround(evidence, _site.Position, 4f, out var position) && position.HasValue)
				{
					return OpStatus.Succeeded;
				}
			}
		}
		if (!_dwelled)
		{
			if (flag2)
			{
				_dwellSec += num;
				if (_dwellSec >= num2)
				{
					_dwelled = true;
					_evidenceAtDwell = facts.Evidence?.RefreshSequence ?? (-1);
				}
			}
			else
			{
				_dwellSec = 0f;
			}
		}
		int num3;
		if (_dwelled)
		{
			if (!flag3)
			{
				FloorObjectEvidenceSnapshot evidence2 = facts.Evidence;
				if ((object)evidence2 != null && evidence2.Available)
				{
					Vector3? playerPosition = evidence2.PlayerPosition;
					if (playerPosition.HasValue)
					{
						Vector3 valueOrDefault = playerPosition.GetValueOrDefault();
						if (evidence2.RefreshSequence > _evidenceAtDwell)
						{
							num3 = (navigationRange.HasArrived(valueOrDefault, _site.Position) ? 1 : 0);
							goto IL_0217;
						}
					}
				}
				num3 = 0;
				goto IL_0217;
			}
			if (flag2)
			{
				Claim = MoveClaim.Hold(Priority);
				return OpStatus.Running;
			}
			_dwelled = false;
			_dwellSec = 0f;
			_evidenceAtDwell = -1L;
		}
		goto IL_0251;
		IL_0251:
		bool sweep = _passageMovement != null && native.Search?.Lanterns?.Avoiding == true;
        bool guardSearch = _passageMovement != null && (sweep || FixedPartyRuntimeBridge.TeamSize > 1) && !flag2;
		bool stalled = guardSearch && _passageMovement.Stalled(facts, native, authority, _site.Position, RoomProbeRange.Radius);
		bool failed = !stalled && _nav.Tick(in facts, native, now, in authority) == OpStatus.Failed;
		if (stalled || (guardSearch && failed && _nav.Failure == FailureKind.Unreachable))
		{
			native.CancelMovement();
			_nav = new NavigateOp(_site.Position, 10, 6, RoomProbeRange.Radius);
			bool exhausted = _passageMovement.RegisterFailure();
            if (exhausted && sweep)
            {
                Failure = FailureKind.Unreachable;
                return OpStatus.Failed;
            }
            if (exhausted)
                PassageProblem = "探查出口时多次重算路线仍无法移动，请检查角色位置和寻路状态。";
			Claim = MoveClaim.Hold(Priority);
			return OpStatus.Running;
		}
		if (failed)
		{
			// A timeout or an unrelated movement failure is not proof the area is impassable.
			Failure = _noStandAttempts == _nav.MaxAttempts && _nav.Failure == FailureKind.Unreachable
				? FailureKind.ProbeNoStand : _nav.Failure;
			return OpStatus.Failed;
		}
		Claim = (flag2 ? MoveClaim.Hold(Priority) : _nav.Claim);
		return OpStatus.Running;
		IL_0217:
		bool flag4 = (byte)num3 != 0;
		if (!flag2)
		{
			_dwelled = false;
			_dwellSec = 0f;
			_evidenceAtDwell = -1L;
			goto IL_0251;
		}
		if (!flag4)
		{
			Claim = MoveClaim.Hold(Priority);
			return OpStatus.Running;
		}
		return OpStatus.Succeeded;
	}

	internal override void OnSuspended()
	{
		base.OnSuspended();
		if (!_dwelled)
		{
			_dwellSec = 0f;
		}
		_lastTickUtc = DateTime.MinValue;
	}

	internal override void OnResumed(DateTime now)
	{
		_lastTickUtc = now;
	}

	internal void OnNoProbeStand(DateTime now)
	{
		int before = _nav.Attempts;
		_nav.OnNavFailed(now);
		if (_site.Kind == ObjectiveSiteKind.Candidate && _nav.Attempts > before)
			_noStandAttempts++;
	}

	internal override void OnNavFailed(DateTime now)
	{
		_nav.OnNavFailed(now);
	}
}
