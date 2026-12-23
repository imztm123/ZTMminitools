// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using System.Text.RegularExpressions;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class CoordTickThrottle
{
	private const double HeartbeatSeconds = 1.5;

	private const float DisplacementThreshold = 0.5f;

	private static readonly Regex OpStateTimerPattern = new Regex(
		@"\b(?:dwell|wait)=[^\s]+|\bnav=\d+/\d+",
		RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static readonly Regex HeadDistancePattern = new Regex(
		@"\s+d=[^\s]+",
		RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private string? _lastStateKey;

	private DateTime _lastWriteAtUtc;

	private Vector3 _lastPosition;

	private bool _hasWritten;

	internal void Reset()
	{
		_lastStateKey = null;
		_lastWriteAtUtc = default(DateTime);
		_lastPosition = default(Vector3);
		_hasWritten = false;
	}

	internal bool ShouldWrite(DateTime nowUtc, string stateKey, Vector3 position)
	{
		if (!_hasWritten
			|| !string.Equals(_lastStateKey, stateKey, StringComparison.Ordinal)
			|| HorizontalDistanceSquared(position, _lastPosition) >= DisplacementThreshold * DisplacementThreshold
			|| (nowUtc - _lastWriteAtUtc).TotalSeconds >= HeartbeatSeconds)
		{
			_hasWritten = true;
			_lastStateKey = stateKey;
			_lastWriteAtUtc = nowUtc;
			_lastPosition = position;
			return true;
		}

		return false;
	}

	internal static string BuildStateKey(
		int floor,
		int room,
		string? objective,
		string? op,
		string? navFailure,
		bool inCombat,
		bool mechanicEngaged,
		string? opState,
		string? head)
	{
		return string.Join("|",
			floor,
			room,
			objective ?? string.Empty,
			op ?? string.Empty,
			navFailure ?? string.Empty,
			inCombat ? "1" : "0",
			mechanicEngaged ? "1" : "0",
			NormalizeOpState(opState),
			NormalizeHead(head));
	}

	internal static string NormalizeOpState(string? opState)
	{
		if (string.IsNullOrEmpty(opState))
		{
			return string.Empty;
		}

		return OpStateTimerPattern.Replace(opState, string.Empty).Trim();
	}

	internal static string NormalizeHead(string? head)
	{
		if (string.IsNullOrEmpty(head))
		{
			return string.Empty;
		}

		return HeadDistancePattern.Replace(head, string.Empty).Trim();
	}

	private static float HorizontalDistanceSquared(Vector3 left, Vector3 right)
	{
		float dx = left.X - right.X;
		float dz = left.Z - right.Z;
		return dx * dx + dz * dz;
	}
}
