// Deep Dungeon Helper modification notice:
// Endpoint correction layer and single-correction-per-endpoint guard.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public enum NavigationCorrectionDecision
{
	Allow,
	CrossLayerRejected,
	RepeatedEndpointRejected
}

/// <summary>
/// A correction is allowed at most once per target endpoint. A later plan that ends at the
/// same endpoint is still rejected until a different endpoint is requested or Reset is called.
/// This is deliberately keyed by endpoint rather than plan id: repeated replans can produce
/// new plan ids for the same stuck endpoint and must not bypass the guard.
/// </summary>
public sealed class NavigationCorrectionGuard
{
	private Vector2? _usedEndpoint;
	private long _lastPlanId;

	public NavigationCorrectionDecision Evaluate(long planId, Vector2 endpoint, float playerY, float endpointY)
	{
		if (!NavigationBridgeSafety.IsCorrectionLayerAllowed(playerY, endpointY))
		{
			return NavigationCorrectionDecision.CrossLayerRejected;
		}
		if (_usedEndpoint.HasValue && Vector2.DistanceSquared(_usedEndpoint.Value, endpoint) <= 0.0025f)
		{
			return NavigationCorrectionDecision.RepeatedEndpointRejected;
		}
		_lastPlanId = planId;
		_usedEndpoint = endpoint;
		return NavigationCorrectionDecision.Allow;
	}

	public void Reset()
	{
		_usedEndpoint = null;
		_lastPlanId = 0L;
	}

	public bool HasUsedEndpoint(Vector2 endpoint)
	{
		return _usedEndpoint.HasValue && Vector2.DistanceSquared(_usedEndpoint.Value, endpoint) <= 0.0025f;
	}
}
