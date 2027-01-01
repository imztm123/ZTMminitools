#nullable enable
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.SmartDiveTp;
using FFXIVClientStructs.FFXIV.Application.Network;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using OmenTools.Info.Game.Packets.Upstream;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

// Optional, player-controlled instant teleport assist.
//
// Aetheryte travel is a native ExecuteCommand(Teleport) followed by a cast.
// This controller intercepts only that command when the global preference is
// enabled. It performs the same sequence as DR's InstantTeleport reference,
// using DDH's own hooks and FCS APIs; DR is not a runtime dependency:
//   1. prevent the original command and send a PositionUpdate below the
//      current ground position with DDH's existing packet sender;
//   2. on the next framework tick invoke the original ExecuteCommand and the
//      native UseActionLocation(GeneralAction 7) call;
//   3. suppress the normal PositionUpdate traffic until the game starts
//      territory transport or reports a failure/cancel.
// The request is never treated as arrival; entrance travel still waits for the
// actual territory change and every DDH state check remains in place.
internal sealed unsafe class InstantTeleportController : IDisposable
{
	private delegate bool ExecuteCommandDelegate(uint command, uint param1, uint param2, uint param3, uint param4);

	private readonly FsdSettings _configuration;
	private readonly NativeDeepDungeonLogMessageSource _logs;
	private readonly DeepDungeon.Fsd.Dalamud.DdhSmartDiveTpEnvironment _packets;
	private readonly InstantTeleportSession _session = new();
	private Hook<ExecuteCommandDelegate>? _commandHook;
	private Hook<ActionManager.Delegates.UseActionLocation>? _actionHook;
	private Hook<ZoneSendPacketDelegate>? _packetHook;
	private string? _failure;
	private bool _disposed;
	private bool _injectingPositionUpdate;
	private bool _loggedBlockedPacket;
	private bool _loggedBlockedAction;
	private bool _loggedDuplicate;
	private uint _pendingCommand;
	private uint _pendingParam1;
	private uint _pendingParam2;
	private uint _pendingParam3;
	private uint _pendingParam4;
	private ulong _pendingTarget;
	private uint _attemptTerritory;
	private long _attemptStartedAt;
	private int _attemptEpoch;
	private uint _lastZoneMoveType;
	private bool _observedZoneMoveType;

	internal bool IsUnavailable => _failure != null;

	internal InstantTeleportController(FsdSettings configuration, NativeDeepDungeonLogMessageSource logs)
	{
		_configuration = configuration;
		_logs = logs;
		_packets = new DeepDungeon.Fsd.Dalamud.DdhSmartDiveTpEnvironment(configuration);
		try
		{
			nint commandAddress = (nint)GameMain.MemberFunctionPointers.ExecuteCommand;
			if (commandAddress == 0)
				throw new InvalidOperationException("GameMain.ExecuteCommand address is unavailable.");
			_commandHook = Service.GameInteropProvider.HookFromAddress<ExecuteCommandDelegate>(commandAddress, ExecuteCommandDetour);
			_commandHook.Enable();
			if (!_commandHook.IsEnabled)
				throw new InvalidOperationException("GameMain.ExecuteCommand hook was not enabled.");

			_actionHook = Service.GameInteropProvider.HookFromAddress<ActionManager.Delegates.UseActionLocation>(
				(nint)ActionManager.MemberFunctionPointers.UseActionLocation, UseActionLocationDetour);
			_actionHook.Enable();
			if (!_actionHook.IsEnabled)
				throw new InvalidOperationException("ActionManager.UseActionLocation hook was not enabled.");

			_packetHook = ZoneSendPacketCompat.TryHook(SendPacketDetour);
			_packetHook.Enable();
			if (!_packetHook.IsEnabled)
				throw new InvalidOperationException("ZoneClient.SendPacket hook was not enabled.");

			_logs.MessageReceived += OnLogMessage;
			Service.Log.Info("[InstantTeleport] Native hooks enabled.");
		}
		catch (Exception ex)
		{
			_failure = ex.GetType().Name + ": " + ex.Message;
			DisposeHooks();
			Service.Log.Warning("[InstantTeleport] Unavailable; normal teleporting will be used: " + _failure);
		}
	}

	// Called once per framework update from FsdEngine. Only arms a bounded
	// cleanup; it never sends extra teleport commands.
	internal void Update()
	{
		if (_disposed || !_session.Active)
			return;
		long now = Environment.TickCount64;
		bool transitioning = Service.Condition[ConditionFlag.BetweenAreas] ||
			Service.Condition[ConditionFlag.BetweenAreas51];
		bool territoryChanged = Service.ClientState.TerritoryType != _attemptTerritory;
		bool playerGone = Service.LocalPlayer is not { IsDead: false };
		if (!transitioning && !territoryChanged && !playerGone && now - _attemptStartedAt < InstantTeleportSession.RequestTimeoutMs)
			return;
		string reason = transitionFailed(transitioning, territoryChanged, playerGone);
		if (_session.ObserveState(now, transitioning || playerGone, territoryChanged))
			LogClear(reason);
	}

	private static string transitionFailed(bool transitioning, bool territoryChanged, bool playerGone)
	{
		if (transitioning) return "area-transition";
		if (territoryChanged) return "territory-changed";
		if (playerGone) return "player-unavailable";
		return "timeout";
	}

	private void OnLogMessage(NativeDeepDungeonLogMessage message)
	{
		if (_disposed)
			return;
		if (_session.ObserveLogMessage(message.Id))
		{
			LogClear("log-message:" + message.Id);
		}
	}

	private bool ExecuteCommandDetour(uint command, uint p1, uint p2, uint p3, uint p4)
	{
		Hook<ExecuteCommandDelegate>? hook = _commandHook;
		if (hook == null)
			return false;
		if (_disposed)
			return hook.Original(command, p1, p2, p3, p4);

		long now = Environment.TickCount64;
		bool transitioning = Service.Condition[ConditionFlag.BetweenAreas] ||
			Service.Condition[ConditionFlag.BetweenAreas51];
		bool playerAvailable = Service.LocalPlayer is { IsDead: false };
		InstantTeleportCommandDisposition disposition = _session.ObserveCommand(
			command, _configuration.InstantTeleportEnabled, playerAvailable, transitioning, now);
		if (disposition == InstantTeleportCommandDisposition.SuppressDuplicate)
		{
			if (!_loggedDuplicate)
			{
				_loggedDuplicate = true;
				Service.Log.Info($"[InstantTeleport] Duplicate teleport command suppressed while {_pendingCommand} is active.");
			}
			return true;
		}
		if (disposition != InstantTeleportCommandDisposition.Intercept)
			return hook.Original(command, p1, p2, p3, p4);

		if (!TrySendPositionUpdate(out string packetFailure))
		{
			_session.Clear();
			Service.Log.Warning("[InstantTeleport] Position update could not be sent; falling back to the original teleport command: " + packetFailure);
			return hook.Original(command, p1, p2, p3, p4);
		}

		_pendingCommand = command;
		_pendingParam1 = p1;
		_pendingParam2 = p2;
		_pendingParam3 = p3;
		_pendingParam4 = p4;
		_pendingTarget = Service.LocalPlayer?.EntityId ?? 0;
		_attemptTerritory = Service.ClientState.TerritoryType;
		_attemptStartedAt = now;
		_attemptEpoch = _session.Epoch;
		_loggedBlockedPacket = false;
		_loggedBlockedAction = false;
		_loggedDuplicate = false;
		Service.Log.Info($"[InstantTeleport] Intercepted command={command} territory={_attemptTerritory} epoch={_attemptEpoch} moveType=0x{_lastZoneMoveType:X8} moveTypeSource={(_observedZoneMoveType ? "observed" : "default")}; scheduling native teleport continuation.");
		try
		{
			_ = Service.Framework.RunOnTick(() => FinishInterceptedTeleport(_attemptEpoch), TimeSpan.Zero);
		}
		catch (Exception ex)
		{
			_session.Clear();
			Service.Log.Warning($"[InstantTeleport] Could not schedule continuation ({ex.GetType().Name}); falling back to the original command.");
			return hook.Original(command, p1, p2, p3, p4);
		}
		return true;
	}

	private void FinishInterceptedTeleport(int epoch)
	{
		if (_disposed || !_session.IsCurrent(epoch))
			return;
		Hook<ExecuteCommandDelegate>? hook = _commandHook;
		if (hook == null)
		{
			_session.Clear();
			return;
		}
		bool commandAccepted;
		try
		{
			commandAccepted = hook.Original(_pendingCommand, _pendingParam1, _pendingParam2, _pendingParam3, _pendingParam4);
		}
		catch (Exception ex)
		{
			_session.Clear();
			Service.Log.Warning($"[InstantTeleport] Original ExecuteCommand threw {ex.GetType().Name}; state cleared.");
			return;
		}
		if (!commandAccepted)
		{
			_session.ObserveCommandResult(false);
			Service.Log.Warning($"[InstantTeleport] Game rejected ExecuteCommand {_pendingCommand}; state cleared.");
			return;
		}

		Hook<ActionManager.Delegates.UseActionLocation>? actionHook = _actionHook;
		ActionManager* manager = ActionManager.Instance();
		if (actionHook == null || manager == null)
		{
			_session.Clear();
			Service.Log.Warning("[InstantTeleport] Native action interface unavailable after command acceptance; state cleared.");
			return;
		}
		Vector3 location = default;
		try
		{
			bool sent = actionHook.Original(manager, (ActionType)5, 7u, _pendingTarget, &location, 0u, 0);
			if (!sent)
			{
				_session.ObserveCommandResult(false);
				Service.Log.Warning("[InstantTeleport] Native UseActionLocation(GeneralAction 7) was not accepted; state cleared.");
				return;
			}
			Service.Log.Info($"[InstantTeleport] Original command={_pendingCommand} dispatched; native GeneralAction 7 sent for target={_pendingTarget:X}; waiting for territory transport.");
		}
		catch (Exception ex)
		{
			_session.Clear();
			Service.Log.Warning($"[InstantTeleport] Native UseActionLocation failed ({ex.GetType().Name}); state cleared.");
		}
	}

	private bool TrySendPositionUpdate(out string failure)
	{
		failure = string.Empty;
		global::Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter? player = Service.LocalPlayer;
		if (player == null)
		{
			failure = "player-unavailable";
			return false;
		}
		int opcode = UpstreamOpcode.PositionUpdateOpcode;
		if (opcode <= 0)
		{
			failure = "position-update-opcode-unavailable";
			return false;
		}
		Vector3 position = player.Position - new Vector3(0f, 100f, 0f);
		byte[] packet = InstantTeleportPolicy.BuildPositionUpdatePacket(opcode, player.Rotation, position, _lastZoneMoveType);
		if (packet.Length == 0)
		{
			failure = "invalid-position-packet";
			return false;
		}
		_injectingPositionUpdate = true;
		try
		{
			string route;
			string? error;
			if (DeepDungeon.Fsd.Dalamud.Actions.SprintPacketSender.TrySendRawUpstreamPacket(packet, out string upstreamFailure))
			{
				route = "network-module";
				error = null;
			}
			else if (_packets.TrySendPacket(packet, out error))
			{
				route = "zone-client-fallback";
			}
			else
			{
				failure = string.IsNullOrEmpty(error) ? upstreamFailure : error;
				return false;
			}
			Service.Log.Info($"[InstantTeleport] Injected PositionUpdate opcode={opcode} moveType=0x{_lastZoneMoveType:X8} position={position} rotation={player.Rotation:F3} route={route}.");
			return true;
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			return false;
		}
		finally
		{
			_injectingPositionUpdate = false;
		}
	}

	private bool UseActionLocationDetour(ActionManager* self, ActionType type, uint id, ulong target,
		Vector3* location, uint extra, byte a7)
	{
		Hook<ActionManager.Delegates.UseActionLocation>? hook = _actionHook;
		if (hook == null)
			return false;
		if (InstantTeleportPolicy.ShouldSuppressTransientAction(_session.Active, (int)type, id))
		{
			if (!_loggedBlockedAction)
			{
				_loggedBlockedAction = true;
				Service.Log.Info("[InstantTeleport] Observed transient Action 5 location call during the teleport sequence; allowing it through (legacy DR 1.9.3.3 behavior, which did not register a pre-use-action-location hook).");
			}
		}
		return hook.Original(self, type, id, target, location, extra, a7);
	}

	private bool SendPacketDetour(ZoneClient* client, nint packet, uint a3, uint a4, bool a5)
	{
		Hook<ZoneSendPacketDelegate>? hook = _packetHook;
		if (hook == null)
			return false;
		if (!_disposed && packet != 0 && !_injectingPositionUpdate)
		{
			int opcode = Marshal.ReadInt32(packet);
			if (opcode == UpstreamOpcode.PositionUpdateOpcode)
			{
				if (_session.Active)
				{
					if (InstantTeleportPolicy.ShouldSuppressPositionUpdate(true, false, opcode, UpstreamOpcode.PositionUpdateOpcode))
					{
						if (!_loggedBlockedPacket)
						{
							_loggedBlockedPacket = true;
							Service.Log.Info("[InstantTeleport] Suppressed normal PositionUpdate packets during the teleport sequence.");
						}
						return false;
					}
				}
				else
				{
					// DR uses MovementManager.GetMoveType(NormalMove0) =
					// current zone movement state << 16. DDH has no public
					// accessor for it, so mirror the high word from the last
					// real PositionUpdate the game sent. This is important:
					// state 0 in a non-zero state zone is silently rejected.
					_lastZoneMoveType = (uint)Marshal.ReadInt32(packet, 36) & 0xFFFF0000u;
					_observedZoneMoveType = true;
				}
			}
		}
		return hook.Original(client, packet, a3, a4, a5);
	}

	internal void Clear(string reason)
	{
		_session.Clear();
		LogClear(reason);
	}

	private void LogClear(string reason)
	{
		if (_disposed)
			return;
		Service.Log.Info($"[InstantTeleport] State cleared: {reason}.");
	}

	private void DisposeHooks()
	{
		if (_packetHook != null)
		{
			try { _packetHook.Dispose(); } catch { }
			_packetHook = null;
		}
		if (_actionHook != null)
		{
			try { _actionHook.Dispose(); } catch { }
			_actionHook = null;
		}
		if (_commandHook != null)
		{
			try { _commandHook.Dispose(); } catch { }
			_commandHook = null;
		}
	}

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		_session.Reset();
		_logs.MessageReceived -= OnLogMessage;
		DisposeHooks();
	}
}
