using System;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

internal sealed class LosDebugOverlay
{
	private long _nextSample;

	private ulong _displayId;

	private string? _label;

	private (ulong Player, byte Type, uint Action, ulong Target)? _lastCast;

	private float _lastElapsed;

	public void Update()
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		ITargetManager targetManager = Service.TargetManager;
		IGameObject target = targetManager.Target;
		IGameObject gameObject = targetManager.MouseOverTarget ?? targetManager.MouseOverNameplateTarget;
		IGameObject gameObject2 = gameObject ?? target;
		if (localPlayer == null || gameObject2 == null)
		{
			_label = null;
			_displayId = 0uL;
		}
		else if (gameObject2.GameObjectId != _displayId || Environment.TickCount64 >= _nextSample)
		{
			_displayId = gameObject2.GameObjectId;
			_nextSample = Environment.TickCount64 + 80;
			CombatSightSample combatSightSample = CombatPositionNavigation.SampleSight(localPlayer.Position, gameObject2.Position);
			_label = $"{((gameObject != null) ? "指向" : "选取")}\u3000{gameObject2.Name.TextValue}\n一般\u3000Y {combatSightSample.Origin.Y:F2}\u3000{Describe(combatSightSample.Normal)}" + (combatSightSample.HasOffset ? $"\n{FormattableString.Invariant($"{combatSightSample.YOffset:+0.##;-0.##;0}")}\u3000Y {combatSightSample.OffsetOrigin.Y:F2}\u3000{Describe(combatSightSample.Offset)}" : string.Empty);
		}
		if (localPlayer == null || !localPlayer.IsCasting)
		{
			_lastCast = null;
			return;
		}
		(ulong, byte, uint, ulong) tuple = (localPlayer.GameObjectId, localPlayer.CastActionType, localPlayer.CastActionId, localPlayer.CastTargetObjectId);
		float currentCastTime = localPlayer.CurrentCastTime;
		(ulong, byte, uint, ulong)? lastCast = _lastCast;
		(ulong, byte, uint, ulong) tuple2 = tuple;
		bool hasValue = lastCast.HasValue;
		if (!hasValue)
		{
			goto IL_02a0;
		}
		if (hasValue)
		{
			(ulong, byte, uint, ulong) valueOrDefault = lastCast.GetValueOrDefault();
			(ulong, byte, uint, ulong) tuple3 = tuple2;
			if (valueOrDefault.Item1 != tuple3.Item1 || valueOrDefault.Item2 != tuple3.Item2 || valueOrDefault.Item3 != tuple3.Item3 || valueOrDefault.Item4 != tuple3.Item4)
			{
				goto IL_02a0;
			}
		}
		int num = ((currentCastTime + 0.02f < _lastElapsed) ? 1 : 0);
		goto IL_02a1;
		IL_02a1:
		_lastCast = tuple;
		_lastElapsed = currentCastTime;
		if (num != 0)
		{
			ulong castTargetObjectId = localPlayer.CastTargetObjectId;
			IGameObject gameObject3 = ((castTargetObjectId == 0L || castTargetObjectId == 3758096384u) ? null : Service.GameObjects.SearchById(castTargetObjectId));
			if (gameObject3 == null && castTargetObjectId != 0 && castTargetObjectId <= uint.MaxValue && castTargetObjectId != 3758096384u)
			{
				gameObject3 = Service.GameObjects.SearchByEntityId((uint)castTargetObjectId);
			}
			Vector3 position = localPlayer.Position;
			CombatSightSample? combatSightSample2 = ((gameObject3 == null) ? ((CombatSightSample?)null) : new CombatSightSample?(CombatPositionNavigation.SampleSight(position, gameObject3.Position)));
			IPluginLog log = Service.Log;
			uint territoryType = Service.ClientState.TerritoryType;
			byte item = tuple.Item2;
			uint item2 = tuple.Item3;
			object? player = Actor(localPlayer);
			object? castTarget = Actor(gameObject3);
			object? selected = Actor(target);
			object? hover = Actor(gameObject);
			object rays;
			if (combatSightSample2.HasValue)
			{
				CombatSightSample valueOrDefault2 = combatSightSample2.GetValueOrDefault();
				rays = new
				{
					yOffset = valueOrDefault2.YOffset,
					origin = Point(valueOrDefault2.Origin),
					offsetOrigin = (valueOrDefault2.HasOffset ? Point(valueOrDefault2.OffsetOrigin) : null),
					end = Point(valueOrDefault2.End),
					normal = valueOrDefault2.Normal.ToString(),
					offset = (valueOrDefault2.HasOffset ? valueOrDefault2.Offset.ToString() : null),
					normalHit = ((valueOrDefault2.Normal == CombatSight.Blocked) ? Point(valueOrDefault2.NormalHit) : null),
					offsetHit = ((valueOrDefault2.HasOffset && valueOrDefault2.Offset == CombatSight.Blocked) ? Point(valueOrDefault2.OffsetHit) : null)
				};
			}
			else
			{
				rays = null;
			}
			log.Information("[FSD.LOS.CastStart] " + JsonSerializer.Serialize(new
			{
				territory = territoryType,
				actionType = item,
				actionId = item2,
				castTargetId = castTargetObjectId,
				elapsed = currentCastTime,
				player = player,
				castTarget = castTarget,
				selected = selected,
				hover = hover,
				rays = rays
			}));
		}
		return;
		IL_02a0:
		num = 1;
		goto IL_02a1;
	}

	public void Draw()
	{
		if (_label != null && Service.LocalPlayer != null)
		{
			Vector2 mousePos = ImGui.GetMousePos();
			ImGuiViewportPtr mainViewport = ImGui.GetMainViewport();
			Vector2 vector = ImGui.CalcTextSize(_label) + 2f * ImGui.GetStyle().WindowPadding;
			Vector2 workPos = mainViewport.WorkPos;
			ImGui.SetNextWindowPos(Vector2.Clamp(max: Vector2.Max(workPos, workPos + mainViewport.WorkSize - vector), value1: mousePos + new Vector2(16f, 22f), min: workPos));
			using var colors = new GuideTheme.ColorScope();
			ImGui.SetNextWindowBgAlpha(1f);
			if (ImGui.Begin("###FsdLosHover", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing))
			{
				ImGui.TextUnformatted(_label);
			}
			ImGui.End();
		}
	}

	private static string Describe(CombatSight sight)
	{
		return sight switch
		{
			CombatSight.Clear => "通过", 
			CombatSight.Blocked => "阻挡", 
			_ => "未知", 
		};
	}

	private static object Point(Vector3 p)
	{
		return new
		{
			x = p.X,
			y = p.Y,
			z = p.Z
		};
	}

	private static object? Actor(IGameObject? actor)
	{
		if (actor != null)
		{
			return new
			{
				id = actor.GameObjectId,
				position = Point(actor.Position)
			};
		}
		return null;
	}
}
