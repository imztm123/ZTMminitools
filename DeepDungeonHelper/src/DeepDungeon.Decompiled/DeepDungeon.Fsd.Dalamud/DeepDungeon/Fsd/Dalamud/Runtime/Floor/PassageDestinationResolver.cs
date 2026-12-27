using System;
using System.Numerics;
using Dalamud.Plugin.Ipc;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class PassageDestinationResolver
{
	private ICallGateSubscriber<Vector3, float, float, Vector3?>? _passageMeshPoint;

	private Vector3 _passageActorPosition;

	private Vector3 _passageWalkPosition;

	private long _passageProjectionGeneration = -1L;

	private DateTime _nextPassageProjectionAt;

	private bool _passageProjectionAccepted;

	public Vector3 ActorPosition => _passageActorPosition;

	public Vector3 WalkingPosition => _passageWalkPosition;

	public bool Projected => _passageProjectionAccepted;

	public Vector3 Resolve(Vector3 actor, long generation)
	{
		if (generation != _passageProjectionGeneration || Vector3.DistanceSquared(actor, _passageActorPosition) > 0.01f)
		{
			_passageProjectionGeneration = generation;
			_passageActorPosition = (_passageWalkPosition = actor);
			_passageProjectionAccepted = false;
			_nextPassageProjectionAt = DateTime.MinValue;
		}
		if (_passageProjectionAccepted || DateTime.UtcNow < _nextPassageProjectionAt)
		{
			return _passageWalkPosition;
		}
		_nextPassageProjectionAt = DateTime.UtcNow.AddSeconds(1.0);
		try
		{
			if (PassageNavigationPolicy.TryProjectActor(actor, moveHelper.VNav.NearestGround(actor), out var projected))
			{
				_passageWalkPosition = projected;
				_passageProjectionAccepted = true;
				return projected;
			}
			if (_passageMeshPoint == null)
			{
				_passageMeshPoint = Service.PluginInterface.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
			}
			if (_passageMeshPoint.HasFunction && PassageNavigationPolicy.TryProjectActor(actor, _passageMeshPoint.InvokeFunc(actor, 0.25f, 4f), out var destination))
			{
				_passageWalkPosition = destination;
				_passageProjectionAccepted = true;
				Service.Log.Info($"[FloorPhase] Passage walking destination: actor={actor}, mesh={destination}, generation={generation}");
			}
		}
		catch
		{
		}
		return _passageWalkPosition;
	}
}
