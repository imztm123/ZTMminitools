using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class EncounterDriver
{
	private EngageBossOp? _op;

	private ulong _encounterId;

	private OpStatus _lastReported;

	private bool _reported;

	internal EngageBossOp? Current => _op;

	internal ulong EncounterId => _encounterId;

	internal OpStatus LastReported => _lastReported;

	internal bool HasReported => _reported;

	internal FloorOperation? EnsureOp(EncounterPlanningSnapshot? snapshot, out bool newIdentity)
	{
		newIdentity = false;
		if (snapshot == null)
		{
			return _op;
		}
		if (_op != null && _encounterId == snapshot.EncounterId)
		{
			return _op;
		}
		_op?.OnRetired();
		_encounterId = snapshot.EncounterId;
		_op = new EngageBossOp(_encounterId);
		_reported = false;
		newIdentity = true;
		return _op;
	}

	internal bool Observe(OpStatus status)
	{
		if (_reported && status == _lastReported)
		{
			return false;
		}
		_reported = true;
		_lastReported = status;
		return true;
	}

	internal void Retire()
	{
		_op?.OnRetired();
		_op = null;
		_encounterId = 0uL;
		_reported = false;
		_lastReported = OpStatus.Running;
	}
}
